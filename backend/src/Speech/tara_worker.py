"""Private Tara worker. The parent sends one 16 kHz mono float32 take at
a time, prefixed with its sample count, language code and beam count.
No filenames, text prompts, audio or transcripts go to a network service.
"""
import hashlib
import json
import os
from pathlib import Path
import struct
import sys
import threading

os.environ.update(HF_HUB_OFFLINE="1", TRANSFORMERS_OFFLINE="1",
                  HF_HUB_DISABLE_TELEMETRY="1", TOKENIZERS_PARALLELISM="false")
PROTOCOL = sys.stdout
sys.stdout = sys.stderr
ASSETS = {
    "config.json": "c4af6913be5b4ce974ed82f4ebe45d95b262521010389bfc67bb9bf09a6b2255",
    "generation_config.json": "71c4692f1148a9fa0e923ee91100223930a6b4bb54a2ee221c10228de0e9dab0",
    "tokenizer.json": "a7f550dd078671273f0bebe8bdc9b3e57467792d6f721a78a8bc7fe7c4cf12c3",
    "preprocessor_config.json": "7ccc62c6f2765af1f3b46c00c9b5894426835a05021c8b9c01eecb6dfb542711",
}


def build_greedy_graph(torch, model, suppressed, initial, eos, stream):
    """Capture one CUDA token step. All model inputs have fixed device addresses.

    Only the graph and cleared working buffers survive between requests. The
    encoder and prefix always run on the current audio and language. Capture
    once after warmup, then replay until the same end token as normal generation.
    """
    from transformers import StaticCache, EncoderDecoderCache
    config = model.config
    device = "cuda"
    limit = config.max_target_positions
    cache = EncoderDecoderCache(
        StaticCache(config=config, max_cache_len=limit),
        StaticCache(config=config, max_cache_len=config.max_source_positions))
    query = torch.zeros((1, 1), device=device, dtype=torch.long)
    pos = torch.zeros(1, device=device, dtype=torch.long)
    timeline = torch.arange(limit, device=device)
    banned = torch.tensor(suppressed, device=device, dtype=torch.long)
    initial = torch.tensor(initial or [], device=device, dtype=torch.long)
    # After prefix decoding the cross-attention layers read the current
    # clip's cached projections. This empty marker only selects that branch.
    marker = torch.empty((1, 0, config.d_model), device=device, dtype=model.dtype)
    graph = None

    def step(tokens, position, context):
        # Mask unused slots, including any overwritten during graph warmup.
        allowed = timeline[None, :] <= position[:, None]
        out = model.model.decoder(input_ids=tokens, encoder_hidden_states=context,
            attention_mask=allowed[None, None, :, :], past_key_values=cache,
            use_cache=True, cache_position=position, return_dict=True)
        return model.proj_out(out.last_hidden_state[:, -1]).float().index_fill_(1, banned, -float("inf"))

    def advance():
        logits = step(query, pos, marker)
        query.copy_(logits.argmax(-1, keepdim=True))
        pos.add_(1)

    def run(features, prefix, length):
        nonlocal graph
        try:
            context = model.model.encoder(features, return_dict=True).last_hidden_state
            prefix_ids = torch.tensor([prefix], device=device, dtype=torch.long)
            start = len(prefix)
            logits = step(prefix_ids, timeline[:start], context)
            current = logits.index_fill_(1, initial, -float("inf")).argmax(-1, keepdim=True)
            value = current.item()
            if value == eos:
                return [eos]
            if len(cache.is_updated) != config.decoder_layers or not all(cache.is_updated.values()):
                raise RuntimeError("Incomplete Tara attention cache")
            if graph is None:
                stream.wait_stream(torch.cuda.current_stream())
                with torch.cuda.stream(stream):
                    query.copy_(current)
                    pos.fill_(start)
                    for _ in range(3):
                        advance()
                torch.cuda.current_stream().wait_stream(stream)
                candidate = torch.cuda.CUDAGraph()
                with torch.cuda.graph(candidate, stream=stream):
                    advance()
                graph = candidate
            query.copy_(current)
            pos.fill_(start)
            tokens = [value]
            for _ in range(length - 1):
                graph.replay()
                value = query.item()
                tokens.append(value)
                if value == eos:
                    break
            return tokens
        finally:
            query.zero_()
            pos.zero_()
            cache.self_attention_cache.reset()
            cache.cross_attention_cache.reset()
            cache.is_updated.clear()

    return run


def load(weights, *, idle_seconds=20):
    import numpy as np
    import torch
    from safetensors.torch import load_file
    from tokenizers import Tokenizer
    from transformers import WhisperConfig, WhisperFeatureExtractor, WhisperForConditionalGeneration
    from transformers.generation import GenerationMixin

    root = Path(sys.prefix) / "assets"
    for name, expected in ASSETS.items():
        if hashlib.sha256((root / name).read_bytes()).hexdigest() != expected:
            raise ValueError("Invalid Tara asset")
    tokenizer = Tokenizer.from_file(str(root / "tokenizer.json"))
    ids = [tokenizer.token_to_id("<|" + t + "|>") for t in
           ("startoftranscript", "en", "hi", "mixedcode", "transcribe", "notimestamps", "endoftext")]
    if ids != [50258, 50259, 50276, 51866, 50360, 50364, 50257]:
        raise ValueError("Unexpected Tara vocabulary")
    sot, en, hi, mixed, transcribe, nts, eos = ids
    prompts = {0: [sot, en, transcribe, nts], 1: [sot, hi, transcribe, nts],
               2: [sot, hi, mixed, transcribe, nts]}
    generation = json.loads((root / "generation_config.json").read_bytes())
    extractor = WhisperFeatureExtractor.from_json_file(str(root / "preprocessor_config.json"))
    config = WhisperConfig.from_json_file(str(root / "config.json"))
    torch.set_num_threads(min(6, max(1, os.cpu_count() or 4)))
    device = "cuda" if torch.cuda.is_available() else "cpu"
    dtype = (torch.bfloat16 if torch.cuda.is_bf16_supported() else torch.float16) if device == "cuda" else torch.float32
    # Build on meta to avoid allocating a second full CPU copy at startup.
    with torch.device("meta"):
        model = WhisperForConditionalGeneration(config)
    state = load_file(weights, device="cpu")
    missing, unexpected = model.load_state_dict(state, strict=False, assign=True)
    if unexpected or set(missing) - {"proj_out.weight"}:
        raise ValueError("Invalid Tara weights")
    model.tie_weights()
    del state
    model.eval().to(device=device, dtype=dtype)
    suppressed = sorted(set(generation.get("suppress_tokens") or []) | set(range(sot, config.vocab_size)))

    # GPU working buffers only. Keep no per-request tensors in this timer.
    lock = threading.Lock()
    graph = None
    capture_stream = None
    failed = False
    expiry = None

    def release():
        nonlocal graph
        graph = None
        torch.cuda.empty_cache()

    def expire():
        nonlocal expiry
        with lock:
            if threading.current_thread() is expiry:
                expiry = None
                release()

    @torch.inference_mode()
    def decode(samples, lang, beams, use_graph):
        nonlocal graph, failed, capture_stream
        # Generic generation retains the exact Tara decoder prefix. Whisper's
        # language/prompt helpers can rebuild it without the mixed-code token.
        features = extractor(samples, sampling_rate=16000, return_tensors="pt").input_features
        features = features.to(device=device, dtype=dtype)
        prefix = prompts[lang]
        length = min(448 - len(prefix), max(48, int(len(samples) / 16000 * 19) + 16))
        if use_graph and not failed:
            # Unsupported drivers and GPUs with too little memory can still
            # use the original generator. Do not retry capture on every word.
            try:
                if graph is None:
                    # CUDA keeps a BLAS workspace per stream. Reuse a single
                    # side stream even when the graph expires between phrases.
                    if capture_stream is None:
                        capture_stream = torch.cuda.Stream()
                    graph = build_greedy_graph(torch, model, suppressed,
                                               generation.get("begin_suppress_tokens"), eos, capture_stream)
                tokens = graph(features, prefix, length)
                return tokenizer.decode(tokens, skip_special_tokens=True).strip(), tokens[-1] != eos
            except (RuntimeError, ImportError, AttributeError, TypeError, ValueError, NotImplementedError):
                failed = True
            release()
        result = GenerationMixin.generate(
            model, inputs=features,
            decoder_input_ids=torch.tensor([prefix], device=device),
            max_new_tokens=length,
            num_beams=beams, do_sample=False, use_cache=True,
            suppress_tokens=suppressed, begin_suppress_tokens=generation.get("begin_suppress_tokens"),
            pad_token_id=eos, eos_token_id=eos, bos_token_id=eos,
            decoder_start_token_id=sot, return_dict_in_generate=False)
        tokens = result[0].tolist()
        if tokens[:len(prefix)] != prefix:
            raise ValueError("Decoder prefix mismatch")
        words = tokenizer.decode(tokens[len(prefix):], skip_special_tokens=True).strip()
        return words, tokens[-1] != eos

    def recognize(buffer, lang, beams, use_graph):
        audio = np.frombuffer(buffer, dtype="<f4")
        if not np.isfinite(audio).all():
            raise ValueError("Invalid audio")
        parts = []
        review = False
        while len(audio):
            end = len(audio)
            if end > 30 * 16000:
                # Cut only near the end of a window, at the quietest 40 ms.
                # No overlap, omitted samples or previous-text conditioning.
                window = audio[24 * 16000:29 * 16000].reshape(-1, 640)
                energy = np.mean(window ** 2, axis=1)
                end = 24 * 16000 + int(energy.argmin()) * 640 + 320
                review |= float(energy.min()) > 0.003 ** 2
            text, truncated = decode(audio[:end], lang, beams, use_graph)
            audio = audio[end:]
            if text:
                parts.append(text)
            review |= truncated or not text
        return {"text": " ".join(parts), "review": bool(review), "device": device,
                "graph": use_graph and not failed}

    def transcribe(buffer, lang, beams, *, accelerate=True):
        nonlocal expiry
        with lock:
            if expiry is not None:
                expiry.cancel()
                expiry = None
            use_graph = device == "cuda" and beams == 1 and accelerate
            if not use_graph and graph is not None:
                # Leave room for the larger three-beam Accuracy search.
                release()
            result = recognize(buffer, lang, beams, use_graph)
            if device == "cuda":
                torch.cuda.empty_cache()
                if graph is not None:
                    expiry = threading.Timer(idle_seconds, expire)
                    expiry.daemon = True
                    expiry.start()
            return result

    return transcribe


def main():
    transcribe = load(sys.argv[1])
    source = sys.stdin.buffer
    while header := source.read(6):
        count, language, beams = struct.unpack("<IBB", header)
        if count < 1600 or count > 16000 * 120 or language > 2 or beams not in (1, 3):
            raise ValueError("Invalid request")
        data = bytearray(4 * count)
        try:
            if source.readinto(data) != len(data):
                return
            print(json.dumps(transcribe(data, language, beams), ensure_ascii=True), file=PROTOCOL, flush=True)
        finally:
            data[:] = bytes(len(data))


if __name__ == "__main__":
    main()
