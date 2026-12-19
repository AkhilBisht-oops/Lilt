"""Prepare unsplit public HiACC adult test clips on the ephemeral CI runner.

Shruti Singh, HiACC, Zenodo 15551669 (CC BY 4.0), via the Trelis adult
evaluation split. Evaluation only. No remote code, training or uploads.
"""
import hashlib
import io
import json
from pathlib import Path
import re
import sys
import time
import urllib.request

import numpy as np
import pyarrow.parquet as pq
import soundfile as sf

OUT = Path(sys.argv[1])
OUT.mkdir(exist_ok=True)
HUB = "https://huggingface.co/"


def fetch(url, limit):
    for attempt in range(2):
        try:
            req = urllib.request.Request(url, headers={"User-Agent": "LiltSpeechCheck/1"})
            with urllib.request.urlopen(req, timeout=70) as response:
                payload = response.read(limit + 1)
            if len(payload) > limit:
                raise ValueError("Unexpected response size")
            return payload
        except OSError:
            if attempt:
                raise
            time.sleep(2)


def artifact(kind, repo, suffix, cap, pinned=None):
    info = json.loads(fetch(HUB + f"api/{kind}/{repo}?blobs=true", 2000000))
    rev = info["sha"]
    if not re.fullmatch("[0-9a-f]{40}", rev):
        raise ValueError("Invalid revision")
    items = sorted((item for item in info["siblings"] if item["rfilename"].endswith(suffix)),
                   key=lambda row: row["rfilename"])
    entry = items[0]
    path = entry["rfilename"]
    if not re.fullmatch(r"[\w./-]+", path) or ".." in path:
        raise ValueError("Invalid source path")
    prefix = HUB + ("datasets/" if kind == "datasets" else "") + repo
    digest = pinned or (entry.get("lfs") or {}).get("sha256")
    if not digest:
        pointer = fetch(f"{prefix}/raw/{rev}/{path}", 4096)
        digest = re.search(rb"sha256:([a-f0-9]{64})", pointer).group(1).decode()
    print("SOURCE", repo, rev, path, digest, flush=True)
    data = fetch(f"{prefix}/resolve/{rev}/{path}", cap)
    if hashlib.sha256(data).hexdigest() != digest:
        raise ValueError("Hash mismatch")
    print("VERIFIED", repo, rev, path, len(data), digest, (info.get("cardData") or {}).get("license"), flush=True)
    return data


def prepare():
    data = artifact("datasets", "Trelis/hiacc-adult-test-eval", ".parquet", 130000000)
    table = pq.read_table(io.BytesIO(data), columns=["audio", "id", "pid", "transcription"])
    clips = []
    for row in sorted(table.to_pylist(), key=lambda r: r["id"]):
        label = row["transcription"].strip()
        tokens = re.findall(r"[a-zA-Z]+|[\u0900-\u0963]+", label)
        hindi = sum(ord(w[0]) > 127 for w in tokens)
        english = len(tokens) - hindi
        transitions = sum(a[0].isascii() != b[0].isascii() for a, b in zip(tokens, tokens[1:]))
        if min(hindi, english) < 2 or transitions < 1:
            continue
        audio = row["audio"]
        binary = audio["bytes"] if isinstance(audio, dict) else audio
        if not binary:
            continue
        samples, rate = sf.read(io.BytesIO(binary), dtype="float32", always_2d=True)
        duration = len(samples) / rate
        if not 2.0 <= duration <= 6.0:
            continue
        mono = samples.mean(axis=1)
        if rate != 16000:
            from scipy.signal import resample_poly
            from math import gcd
            factor = gcd(rate, 16000)
            mono = resample_poly(mono, 16000 // factor, rate // factor)
        frames = mono[:len(mono)//320*320].reshape(-1, 320)
        voiced = np.flatnonzero(np.mean(frames * frames, axis=1) >= .002 ** 2)
        if len(voiced) < 20 or np.diff(voiced).max() > 35:
            continue
        clips.append((transitions < 2, row["id"], row["pid"], label, mono))
    selected = []
    seen = set()
    for distinct in (True, False):
        for _, key, speaker, label, mono in sorted(clips, key=lambda c: c[:2]):
            if key in selected or (distinct and speaker in seen):
                continue
            seen.add(speaker)
            idx = len(selected)
            (OUT / f"{idx}.txt").write_text(label, encoding="utf-8")
            (OUT / f"{idx}.pcm").write_bytes(np.rint(np.clip(mono, -1, 1) * 32767).astype("<i2").tobytes())
            selected.append(key)
            if len(selected) == 12:
                print("Public HiACC selection", len(seen), "speakers", selected, flush=True)
                return
    raise RuntimeError(f"Only {len(selected)} qualifying clips")


prepare()
try:
    weights = artifact("models", "altslate/whisper-small-hinglish", "ggml-q5_0.bin", 210000000)
except Exception as error:
    print("AltSlate unavailable", type(error).__name__, flush=True)
    weights = artifact("models", "bhullar17noor/whisper-hindi2hinglish-apex-ggml",
                       "whisper-hindi2hinglish-apex-q5_0.bin", 580000000,
                       "9d877151b15cec1feb9110cfbc0a3162cf377bcc0ab1935174226f461cf60f13")
(OUT / "trial.bin").write_bytes(weights)
