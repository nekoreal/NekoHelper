"""Local test voices for number recognition. No microphone or playback."""

import array
import json
from pathlib import Path

import torch


ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "artifacts/asr-numbers"
CASES = {
    "volume": [
        ("ноль", 0), ("один", 1), ("пять", 5), ("десять", 10), ("пятнадцать", 15),
        ("шестнадцать", 16), ("двадцать пять", 25), ("тридцать", 30), ("пятьдесят", 50),
        ("шестьдесят", 60), ("восемьдесят пять", 85), ("девяносто девять", 99), ("сто", 100),
        ("громкость музыки сто", 100), ("громкость музыки двадцать пять процентов", 25),
        ("громкость музыки на пятьдесят", 50), ("громкость музыки до сорока процентов", 40),
        ("на двадцать два пожалуйста", 22), ("процентов на тридцать", 30),
    ],
    "timer": [
        ("таймер на двадцать одну минуту", 1260), ("таймер на две с половиной минуты", 150),
        ("таймер на одну минуту и тридцать секунд", 90), ("таймер на полторы минуты", 90),
    ],
    "replay": [
        ("последние сто двадцать секунд", 120), ("последнюю минуту", 60),
        ("две минуты и пять секунд", 125), ("полторы минуты", 90),
    ],
}


if __name__ == "__main__":
    torch.set_num_threads(1)
    torch.manual_seed(2026)
    OUT.mkdir(exist_ok=True, parents=True)
    model = torch.package.PackageImporter(str(ROOT / "models/silero/v5_6_ru.pt")).load_pickle("tts_models", "model")
    model.to(torch.device("cpu"))
    items = []
    with torch.inference_mode():
        for speaker in ("aidar", "xenia"):
            for kind, cases in CASES.items():
                for phrase, expected in cases:
                    voice = model.apply_tts(text=phrase.capitalize() + ".", speaker=speaker, sample_rate=24000)
                    audio = torch.nn.functional.interpolate(
                        voice.view(1, 1, -1), scale_factor=2 / 3, mode="linear", align_corners=False).flatten()
                    pcm = array.array("h", (audio.clamp(-1, 1) * 32767).short().tolist())
                    file = f"number-{len(items):03}.pcm"
                    (OUT / file).write_bytes(bytes(9600) + pcm.tobytes() + bytes(64000))
                    items.append(dict(file=file, kind=kind, speaker=speaker, phrase=phrase, expected=expected))
    (OUT / "cases.json").write_text(json.dumps(items, ensure_ascii=False, indent=1), encoding="utf-8")
    print(f"Generated {len(items)} samples.")
