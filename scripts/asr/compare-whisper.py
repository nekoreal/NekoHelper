"""Compare saved TinyASR transcripts with the Whisper CLI invocation used by Nika."""
import argparse
import ctypes
import ctypes.wintypes as wt
import json
from pathlib import Path
import statistics
import subprocess
import tempfile
import time
import wave

from report import OUT, distance, words

ROOT = Path(__file__).resolve().parents[2]
MODEL = ROOT / "models/ggml-large-v3-turbo-q5_0.bin"


class MemoryCounters(ctypes.Structure):
    _fields_ = [("size", wt.DWORD), ("faults", wt.DWORD)] + [
        (name, ctypes.c_size_t) for name in
        ("peak", "current", "peak_paged", "paged", "peak_nonpaged", "nonpaged", "pagefile", "peak_pagefile")
    ]


memory_info = ctypes.windll.psapi.GetProcessMemoryInfo
memory_info.argtypes = [wt.HANDLE, ctypes.POINTER(MemoryCounters), wt.DWORD]
process_times = ctypes.windll.kernel32.GetProcessTimes
process_times.argtypes = [wt.HANDLE] + [ctypes.POINTER(ctypes.c_uint64)] * 4
ctypes.windll.kernel32.SetErrorMode(0x0001)


def whisper(sample, scratch, backend, verbose=False):
    wav = scratch / "command.wav"
    output = scratch / "result"
    output.with_suffix(".txt").unlink(missing_ok=True)
    with wave.open(str(wav), "wb") as stream:
        stream.setparams((1, 2, 16000, 0, "NONE", "not compressed"))
        stream.writeframes((OUT / sample["file"]).read_bytes())
    engine = ROOT / ".tools/whisper"
    if backend == "cuda":
        engine /= "cuda12"
    exe = engine / "Release/whisper-cli.exe"
    args = [str(exe), "-m", str(MODEL), "-f", str(wav), "-l", "ru", "-t", "6",
            "-nt", "-otxt", "-of", str(output), "-nf"]
    if not verbose:
        args.append("-np")
    if backend == "cpu":
        args.append("-ng")
    start = time.perf_counter()
    with (scratch / "whisper.log").open("w+b") as log:
        with subprocess.Popen(args, stdout=log, stderr=log, creationflags=subprocess.CREATE_NO_WINDOW) as child:
            try:
                status = child.wait(timeout=35)
            except subprocess.TimeoutExpired:
                child.kill()
                child.wait()
                raise
            elapsed = time.perf_counter() - start
            mem = MemoryCounters(size=ctypes.sizeof(MemoryCounters))
            handle = int(child._handle)
            ram = mem.peak / 2**20 if memory_info(handle, ctypes.byref(mem), mem.size) else None
            times = [ctypes.c_uint64() for _ in range(4)]
            cpu = (times[2].value + times[3].value) / 1e7 if process_times(
                handle, *(ctypes.byref(t) for t in times)) else None
        log.seek(0)
        details = log.read().decode("utf-8", errors="replace")
    if status or not output.with_suffix(".txt").is_file():
        raise RuntimeError(f"{backend} exit {status}: {details[-2000:]}")
    text = output.with_suffix(".txt").read_text(encoding="utf-8").strip()
    return dict(sample, text="" if text.startswith("[") and text.endswith("]") else text,
                seconds=elapsed, cpu_seconds=cpu, peak_mib=ram, backend=backend), details


def summarize(results):
    tiny = {row["file"]: row for row in json.loads((OUT / "tiny.json").read_text(encoding="utf-8"))["results"]}
    low = {row["file"]: row for row in json.loads((OUT / "low.json").read_text(encoding="utf-8"))["results"]}
    for group in ("command", "noise", "real"):
        print(group, flush=True)
        rows = [r for r in results if r["group"] == group]
        if not rows:
            continue
        for label, chosen in (("tiny", [tiny[r["file"]] for r in rows]),
                              ("low", [low[r["file"]] for r in rows]), ("whisper", rows)):
            scores = [(words(r["ref"], group != "real"), words(r["text"], group != "real")) for r in chosen]
            errors = sum(distance(a, b) for a, b in scores)
            total = sum(len(a) for a, _ in scores)
            print(f"  {label} WER {errors}/{total} ({100*errors/total:.2f}%), "
                  f"exact {sum(a == b for a,b in scores)}/{len(scores)}", flush=True)
            delays = [r["endMs"] for r in chosen if r.get("endMs") is not None]
            if group != "real" and delays:
                print(f"    median audio end to final transcript {statistics.median(delays):.0f} ms", flush=True)
        latencies = sorted(r["seconds"] for r in rows)
        print(f"  whisper wall median {statistics.median(latencies):.3f}s, "
              f"p90 {latencies[(len(latencies)*9-1)//10]:.3f}s", flush=True)
        for field in ("cpu_seconds", "peak_mib"):
            vals = [r[field] for r in rows if r[field] is not None]
            if vals:
                print(f"  whisper {field} median {statistics.median(vals):.2f}, max {max(vals):.2f}", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--probe", action="store_true")
    parser.add_argument("--names", action="store_true", help="Check all voices for commands with names.")
    parser.add_argument("--stride", type=int, default=1, choices=(1, 2, 4))
    args = parser.parse_args()
    samples = json.loads((OUT / "samples.json").read_text(encoding="utf-8"))
    sets = [[s for s in samples if s["group"] == group][::args.stride] for group in ("command", "noise", "real")]
    sequence = [s for group in sets for s in group]
    target = OUT / "whisper.json"
    if args.names:
        # With stride 2 these commands fall between the selected samples.
        names = ("террария", "ютуб", "бакшот рулет", "мияги", "телеграм")
        sequence = [s for s in samples if s["group"] in ("command", "noise")
                    and any(name in s["ref"] for name in names)]
        target = OUT / "whisper-names.json"
    with tempfile.TemporaryDirectory(prefix="whisper-", dir=OUT) as directory:
        scratch = Path(directory)
        backend = "cuda"
        try:
            sample, log = whisper(sequence[0], scratch, backend, verbose=args.probe)
        except (RuntimeError, OSError, subprocess.TimeoutExpired) as error:
            print(str(error), flush=True)
            backend = "cpu"
            sample, log = whisper(sequence[0], scratch, backend, verbose=args.probe)
        print(f"Whisper backend {backend}. First result {sample['seconds']:.3f}s", flush=True)
        (OUT / ("whisper-probe.txt" if args.probe else "whisper-backend.txt")).write_text(log, encoding="utf-8")
        if not args.probe:
            results = [sample]
            for idx, clip in enumerate(sequence[1:], 2):
                result, _ = whisper(clip, scratch, backend)
                results.append(result)
                if idx % 10 == 0:
                    print(f"{idx}/{len(sequence)}", flush=True)
                target.write_text(json.dumps(results, ensure_ascii=False), encoding="utf-8")
            summarize(results)
