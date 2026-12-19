"""Prepare unsplit public HiACC adult test clips on the ephemeral CI runner.

Shruti Singh, HiACC, Zenodo 15551669 (CC BY 4.0), via the Trelis adult
evaluation split. Evaluation only. No remote code, training or uploads.
"""
import hashlib
import io
import re
from pathlib import Path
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


# From the original selection of short Hindi/English clips, one per speaker.
# First four used for context selection. The remaining eight are held out.
IDS = ["AD09028", "AD13003", "AD15008", "AD16003", "AD21044", "AD22076",
       "AD25017", "AD27006", "AD28011", "AD31015", "AD34057", "AD35010"]


def prepare():
    source = HUB + "datasets/Trelis/hiacc-adult-test-eval/resolve/" + (
        "45782b4752f1e353173cd0b940332a984fc0a249/data/adult_test-00000-of-00001.parquet")
    data = fetch(source, 75427780)
    if hashlib.sha256(data).hexdigest() != "9f16c79b0fed4ad1129d69b40624401b55ed217c02976de97c641243deb79dfa":
        raise ValueError("Unexpected public evaluation split")
    table = pq.read_table(io.BytesIO(data), columns=["audio", "id", "pid", "transcription"])
    rows = {row["id"]: row for row in table.to_pylist()}
    previous = {rows[key]["pid"] for key in IDS}
    if len(previous) != len(IDS):
        raise ValueError("Expected distinct speakers")
    # Reserve eight more sentences without scoring them during tuning.
    # Selection uses the reference scripts, speaker ID and duration only.
    more = []
    for key in sorted(rows):
        if key in IDS:
            continue
        row = rows[key]
        tokens = re.findall(r"[a-zA-Z]+|[\u0900-\u0963]+", row["transcription"] or "")
        en = sum(w[0].isascii() for w in tokens)
        if min(en, len(tokens) - en) < 2:
            continue
        audio = row["audio"]
        binary = audio["bytes"] if isinstance(audio, dict) else audio
        if not binary:
            continue
        info = sf.info(io.BytesIO(binary))
        if not 2 <= info.duration <= 6:
            continue
        switches = sum(a[0].isascii() != b[0].isascii() for a, b in zip(tokens, tokens[1:]))
        more.append((row["pid"] in previous, switches < 2, key))
    additional = []
    speakers = set()
    for unique in (True, False):
        for _, _, key in sorted(more):
            pid = rows[key]["pid"]
            if key in additional or (unique and pid in speakers):
                continue
            additional.append(key)
            speakers.add(pid)
            if len(additional) == 8:
                break
        if len(additional) == 8:
            break
    if len(additional) != 8:
        raise ValueError("Expected eight additional mixed sentences")
    print("Reserved HiACC clips", additional, "speakers", len(speakers), "new speakers", len(speakers - previous))
    for idx, key in enumerate(IDS + additional):
        row = rows[key]
        label = row["transcription"].strip()
        audio = row["audio"]
        binary = audio["bytes"] if isinstance(audio, dict) else audio
        samples, rate = sf.read(io.BytesIO(binary), dtype="float32", always_2d=True)
        if not 2.0 <= len(samples) / rate <= 6.0:
            raise ValueError("Unexpected clip duration")
        mono = samples.mean(axis=1)
        if rate != 16000:
            from scipy.signal import resample_poly
            from math import gcd
            factor = gcd(rate, 16000)
            mono = resample_poly(mono, 16000 // factor, rate // factor)
        (OUT / f"{idx}.txt").write_text(label, encoding="utf-8")
        (OUT / f"{idx}.pcm").write_bytes(np.rint(np.clip(mono, -1, 1) * 32767).astype("<i2").tobytes())
    print("Public HiACC selection", len(IDS), "speakers", IDS, flush=True)


if __name__ == "__main__":
    prepare()
