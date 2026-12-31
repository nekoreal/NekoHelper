"""Score the independent AsrBenchmark runs without loading any speech models."""

import json
import re
import statistics
from pathlib import Path

OUT = Path(__file__).resolve().parents[2] / "artifacts/asr-compare"
SPELLINGS = {
    "steam": "стим", "discord": "дискорд", "youtube": "ютуб", "github": "гитхаб",
    "telegram": "телеграм", "terraria": "террария", "miyagi": "мияги",
    "buckshot roulette": "бакшот рулет", "20": "двадцать", "30": "тридцать", "5": "пять",
}


def words(text, command):
    text = text.lower().replace("ё", "е")
    if command:
        text = text.replace("%", " процентов ")
        for key, value in SPELLINGS.items():
            text = re.sub(r"\b" + key + r"\b", value, text)
    return re.findall(r"[^\W_]+", text)


def distance(reference, actual):
    previous = list(range(len(actual) + 1))
    for i, a in enumerate(reference, 1):
        row = [i]
        for j, b in enumerate(actual, 1):
            row.append(min(previous[j] + 1, row[-1] + 1, previous[j - 1] + (a != b)))
        previous = row
    return previous[-1]


def score(run):
    print(run["variant"], "load ms", round(run["loadMs"]), "loaded MiB", round(run["loaded"]))
    data = run["results"]
    for group in run["groups"]:
        name = group["group"]
        rows = [r for r in data if r["group"] == name]
        print(f'{name:10} sec={group["seconds"]:.1f} cpu/1core={100*group["cpu"]/group["seconds"]:.2f}% '
              f'ws={group["memory"]:.1f}MiB p99={group["p99"]:.1f}ms >100ms={group["late"]}', end=" ")
        if name in ("command", "noise", "real") and run["variant"] != "wake":
            scores = [(words(r["ref"], name != "real"), words(r["text"], name != "real")) for r in rows]
            errors = sum(distance(a, b) for a, b in scores)
            total = sum(len(a) for a, _ in scores)
            print(f'WER={errors}/{total}={100*errors/total:.2f}% exact={sum(a == b for a,b in scores)}/{len(rows)} '
                  f'empty={sum(not b for _,b in scores)}', end=" ")
            if name == "real":
                # FLEURS references sometimes use digits even when the audio spells them out.
                plain = [s for s, r in zip(scores, rows) if not re.search(r"\d", r["ref"])]
                ratio = sum(distance(a, b) for a, b in plain) / sum(len(a) for a, _ in plain)
                print(f'no-digits WER={100*ratio:.2f}% ({len(plain)} phrases)', end=" ")
            else:
                delays = [r["endMs"] for r in rows if r["endMs"] is not None]
                if delays:
                    print(f'end median={statistics.median(delays):.0f}ms p90={sorted(delays)[int(.9*len(delays))]:.0f}ms', end=" ")
        if name in ("negative", "real", "wake", "silence"):
            hits = [r["wakeMs"] for r in rows if r["wakeMs"] is not None]
            print(f'wake={len(hits)}/{len(rows)}', end=" ")
            if name == "wake" and hits:
                plain = [r for r in rows if r["ref"].split(",")[0] == "ника"]
                print(f'ника={sum(r["wakeMs"] is not None for r in plain)}/{len(plain)} '
                      f'median={statistics.median(hits):.0f}ms', end=" ")
        print()


if __name__ == "__main__":
    for engine in ("vosk", "wake", "tiny", "low", "hints", "hints-low"):
        path = OUT / (engine + ".json")
        if path.exists():
            score(json.loads(path.read_text(encoding="utf-8")))
