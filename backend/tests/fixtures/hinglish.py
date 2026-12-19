"""Prepare unsplit public HiACC adult test clips on the ephemeral CI runner.

Shruti Singh, HiACC, Zenodo 15551669 (CC BY 4.0), via the Trelis adult
evaluation split. Evaluation only. No remote code, training or uploads.
"""
import hashlib
import io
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
# The first twelve were used for decoder comparison. Reserve the final
# eight speakers for the paired follow-up.
IDS = ["AD09028", "AD13003", "AD15008", "AD16003", "AD21044", "AD22076",
       "AD25017", "AD27006", "AD28011", "AD31015", "AD34057", "AD35010",
       "AD36007", "AD40019", "AD41018", "AD42094", "AD43053", "AD47005",
       "AD59003", "AD60096"]


def prepare():
    source = HUB + "datasets/Trelis/hiacc-adult-test-eval/resolve/" + (
        "45782b4752f1e353173cd0b940332a984fc0a249/data/adult_test-00000-of-00001.parquet")
    data = fetch(source, 75427780)
    if hashlib.sha256(data).hexdigest() != "9f16c79b0fed4ad1129d69b40624401b55ed217c02976de97c641243deb79dfa":
        raise ValueError("Unexpected public evaluation split")
    table = pq.read_table(io.BytesIO(data), columns=["audio", "id", "pid", "transcription"])
    rows = {row["id"]: row for row in table.to_pylist() if row["id"] in IDS}
    if len({rows[key]["pid"] for key in IDS}) != len(IDS):
        raise ValueError("Expected distinct speakers")
    for idx, key in enumerate(IDS):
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



def weights(repo, name, cap, expected=None):
    import json
    import re
    # Only plain model files. Check the revision, size and published digest.
    info = json.loads(fetch(HUB + "api/models/" + repo + "?blobs=true", 2000000))
    revision = info["sha"]
    if not re.fullmatch("[0-9a-f]{40}", revision):
        raise ValueError("Bad revision")
    entry = next(row for row in info["siblings"] if row["rfilename"] == name)
    sha = entry["lfs"]["sha256"]
    if expected and expected != sha:
        raise ValueError("Unexpected content")
    data = fetch(f"{HUB}{repo}/resolve/{revision}/{name}", cap)
    if hashlib.sha256(data).hexdigest() != sha:
        raise ValueError("Digest mismatch")
    print("CHECKED", name, repo, revision, len(data), sha, flush=True)
    (OUT / name).write_bytes(data)


if __name__ == "__main__":
    prepare()
    try:
        weights("anish2305/airnote-hinglish-stt-ggml", "ggml-oriserve-hinglish-q8_0.bin", 85000000)
    except Exception as error:
        print("Swift unavailable", type(error).__name__)
    try:
        weights("dedruck27/whisper-hindi2hinglish-apex-ggml", "ggml-hinglish-apex-q5_0.bin", 580000000,
                "9d877151b15cec1feb9110cfbc0a3162cf377bcc0ab1935174226f461cf60f13")
    except Exception as error:
        print("Apex unavailable", type(error).__name__)
