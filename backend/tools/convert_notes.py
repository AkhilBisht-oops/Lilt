"""Convert only Lilt's pinned, tied-embedding Qwen3-1.7B shard to GGUF on Windows."""
import json
from pathlib import Path
import sys

sys.path.insert(0, sys.argv[1])  # Verified pure Python wheel, no site-package changes.
import gguf
import numpy as np

source = Path(sys.argv[2])
config = json.loads((source / "config.json").read_text(encoding="utf-8"))
tokenizer = json.loads((source / "tokenizer.json").read_text(encoding="utf-8"))
if config["architectures"] != ["Qwen3ForCausalLM"] or not config["tie_word_embeddings"]:
    raise ValueError("Unexpected model architecture")

out = gguf.GGUFWriter(sys.argv[3], "qwen3")
out.add_name("Lilt Notes Qwen3 1.7B")
out.add_file_type(int(gguf.LlamaFileType.MOSTLY_BF16))
out.add_context_length(config["max_position_embeddings"])
out.add_embedding_length(config["hidden_size"])
out.add_block_count(config["num_hidden_layers"])
out.add_feed_forward_length(config["intermediate_size"])
out.add_head_count(config["num_attention_heads"])
out.add_head_count_kv(config["num_key_value_heads"])
out.add_key_length(config["head_dim"])
out.add_value_length(config["head_dim"])
out.add_layer_norm_rms_eps(config["rms_norm_eps"])
out.add_rope_freq_base(config["rope_theta"])
out.add_tokenizer_model("gpt2")
out.add_tokenizer_pre("qwen2")
out.add_bos_token_id(config["bos_token_id"])
out.add_eos_token_id(config["eos_token_id"])
out.add_add_bos_token(False)
out.add_add_eos_token(False)
types = gguf.TokenType
vocab = [(f"[PAD{i}]", types.UNUSED) for i in range(config["vocab_size"])]
for token, index in tokenizer["model"]["vocab"].items():
    vocab[index] = (token, types.NORMAL)
for token in tokenizer["added_tokens"]:
    vocab[token["id"]] = (token["content"], types.CONTROL if token["special"] else types.USER_DEFINED)
out.add_token_list([word for word, _ in vocab])
out.add_token_types([int(kind) for _, kind in vocab])
out.add_token_merges([" ".join(merge) for merge in tokenizer["model"]["merges"]])

shard = source / "model-00001-of-00002.safetensors"
with shard.open("rb") as f:
    header = json.loads(f.read(int.from_bytes(f.read(8), "little")))
    base = f.tell()
header.pop("__metadata__", None)
if len(header) != 310:
    raise ValueError("Incomplete Qwen3 model")
names = gguf.get_tensor_name_map(gguf.MODEL_ARCH.QWEN3, config["num_hidden_layers"])
for key, info in header.items():
    name = names.get_name(key, try_suffixes=(".weight",))
    if not name or info["dtype"] != "BF16":
        raise ValueError(f"Unexpected tensor {key}")
    data = np.memmap(shard, mode="r", dtype="<u2", offset=base + info["data_offsets"][0],
                     shape=tuple(info["shape"]))
    if data.ndim == 1:
        out.add_tensor(name, (data.astype(np.uint32) << 16).view(np.float32))
    else:
        out.add_tensor(name, data, raw_dtype=gguf.GGMLQuantizationType.BF16)
out.write_header_to_file()
out.write_kv_data_to_file()
out.write_tensors_to_file()
out.close()
