"""Compare Tara's CUDA graph with its original greedy decoding on public HiACC clips.

Run with the installed Tara interpreter. Arguments are the local model file
and the fixture folder produced by hinglish.py. No text or audio is logged.
"""
from pathlib import Path
import runpy
import statistics
import sys
import time
from unittest.mock import patch

import numpy as np
import torch


def audio(folder, index):
    pcm = np.fromfile(folder / f"{index}.pcm", dtype="<i2")
    if not 15000 <= len(pcm) <= 100000:
        raise ValueError("Unexpected public clip length")
    wave = pcm.astype(np.float32) / 32768
    # Same simulated pauses as CompareLive in HinglishTests.cs.
    signal = np.array(.0001 * np.sin(np.arange(12800 + len(pcm) + 44800) * .04), dtype=np.float32)
    signal[12800:12800 + len(pcm)] = wave
    peak = np.max(np.abs(signal))
    if 0 < peak < .35:
        signal *= min(8, .35 / peak)
    return signal


def compare(load, weights, folder):
    if not torch.cuda.is_available():
        raise RuntimeError("This paired check needs CUDA")
    recognize = load(str(weights), idle_seconds=5)
    torch.cuda.synchronize()
    mib = 1024 * 1024
    base = torch.cuda.memory_allocated()
    print("Weights MiB", base // mib, flush=True)
    order = [1, 4, 6, 7, 10, 12, 16, 19, 0, 3, 5, 8, 9, 11, 14, 15]
    differences = []
    results, times = {}, {False: [], True: []}
    for fast in (False, True):
        if fast:
            # Compare with a warmed decoder, including the normal CUDA workspaces.
            base = torch.cuda.memory_allocated()
            reserved = torch.cuda.memory_reserved()
        torch.cuda.reset_peak_memory_stats()
        for i in order:
            data = audio(folder, i)
            start = time.perf_counter()
            out = recognize(data, 2, 1, accelerate=fast)
            torch.cuda.synchronize()
            ms = round((time.perf_counter() - start) * 1000)
            times[fast].append(ms)
            if out["graph"] != fast:
                raise RuntimeError("GPU acceleration unavailable")
            key = (out["text"], out["review"])
            same = results.setdefault(i, key) == key
            if not same:
                differences.append(i)
            print("CUDA" if fast else "BASE", i, ms, "match", same, flush=True)
        print("Summary", fast, "median", statistics.median(times[fast]), "total", sum(times[fast]),
              "peak MiB", torch.cuda.max_memory_allocated() // mib,
              "reserved MiB", torch.cuda.memory_reserved() // mib, flush=True)
    idle = None
    for cycle in range(3):
        time.sleep(6)
        torch.cuda.synchronize()
        used = torch.cuda.memory_allocated()
        cached = torch.cuda.memory_reserved()
        print("Idle MiB", used // mib, "reserved MiB", cached // mib, flush=True)
        # One additional capture stream may keep its BLAS workspace. A new
        # workspace on each capture would keep growing until the worker exits.
        if used > base + 16 * mib or cached > reserved + 48 * mib:
            raise RuntimeError("Scratch buffers were retained after idle")
        if idle is not None and used > idle + mib:
            raise RuntimeError("Memory grew after recreating the graph")
        idle = used if idle is None else idle
        if cycle < 2:
            repeated = recognize(audio(folder, 1), 2, 1)
            if not repeated["graph"] or results[1] != (repeated["text"], repeated["review"]):
                raise RuntimeError("Inconsistent output after recreating the graph")
    # Simulate a machine where CUDA is usable but graph capture fails.
    with patch.dict(load.__globals__, {"build_greedy_graph": unsupported}):
        for i in (1, 4):
            fallback = recognize(audio(folder, i), 2, 1)
            if fallback["graph"] or results[i] != (fallback["text"], fallback["review"]):
                raise RuntimeError("Unsafe graph fallback")
    if differences:
        raise RuntimeError(f"New output on clips {differences}")


def unsupported(*args):
    raise RuntimeError("Simulated unsupported CUDA graph")


if __name__ == "__main__":
    worker = Path(__file__).resolve().parents[2] / "src" / "Speech" / "tara_worker.py"
    namespace = runpy.run_path(str(worker))
    sys.stdout = namespace["PROTOCOL"]
    compare(namespace["load"], Path(sys.argv[1]), Path(sys.argv[2]))
    print("CUDA comparison, idle recovery and fallback passed.")
