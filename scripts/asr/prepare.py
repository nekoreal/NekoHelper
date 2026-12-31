"""Prepare public Russian speech and local Silero samples. Never opens a microphone."""

import array
import hashlib
import json
import struct
import tarfile
from pathlib import Path

import torch

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "artifacts/asr-compare"
RATE = 16000
COMMANDS = [
    "открой стим", "запусти игру террария", "закрой дискорд", "открой ютуб",
    "открой гитхаб", "запусти игру бакшот рулет", "поставь видео на паузу", "продолжи видео",
    "включи музыку", "включи категорию мияги", "громкость музыки двадцать процентов",
    "следующая песня", "поставь музыку на паузу", "найди музыку для работы",
    "загугли погоду на завтра", "что такое арбуз", "кто такой эйнштейн",
    "начни запись", "останови запись", "включи мгновенный повтор",
    "сохрани последние тридцать секунд", "отметь момент", "покажи последний повтор",
    "отправь в телеграм", "скрой оверлей", "сверни все окна", "что ты умеешь",
    "открой настройки", "через пять минут напомни сделать перерыв",
    "открой стим потом включи музыку потом громкость музыки двадцать процентов",
]
NAMES = "ника нико ник ниик никусь никуль никуля".split()
NEGATIVES = [
    "никита открой окно", "вероника пришла домой", "книга лежит на столе", "никак не работает",
    "никогда не поздно", "это моя любимая музыка", "на улице темно", "не надо ничего делать",
    "у них есть время", "какой сегодня день", "никто не ответил", "включи музыку",
]


def save(group, label, samples, speaker):
    name = f"{group}-{len(items):04}.pcm"
    (OUT / name).write_bytes(samples.tobytes())
    items.append(dict(file=name, group=group, ref=label, speaker=speaker))


def fleurs():
    archive = OUT / "dev.tar.gz"
    with archive.open("rb") as stream:
        assert hashlib.file_digest(stream, "sha256").hexdigest() == (
            "4dc533cd0f312f749bd6d0fe968f3183288d938e07ed97dc141d9f10570457f9")
    seen, chosen = set(), {}
    counts = {"MALE": 0, "FEMALE": 0}
    metadata = (OUT / "dev.tsv").read_bytes()
    assert hashlib.sha256(metadata).hexdigest() == "25d9dc88a7533fc0f303354a8e6d3c8186c557229c9a0024487090a11226171e"
    for row in metadata.decode("utf-8").splitlines():
        number, wav, _, text, _, _, gender = row.split("\t")
        if number in seen or counts[gender] >= 30:
            continue
        chosen[wav] = (text, gender)
        seen.add(number)
        counts[gender] += 1
    with tarfile.open(archive, "r|gz") as tar:
        for member in tar:
            name = Path(member.name).name
            if name not in chosen:
                continue
            text, gender = chosen.pop(name)
            wav = tar.extractfile(member).read()
            assert wav[:4] == b"RIFF" and struct.unpack_from("<HHI", wav, 20) == (3, 1, RATE)
            offset = wav.index(b"data", 36) + 8
            length = struct.unpack_from("<I", wav, offset - 4)[0]
            audio = torch.frombuffer(bytearray(wav[offset:offset + length]), dtype=torch.float32)
            samples = (audio * 32768).round().clamp(-32768, 32767).short()
            save("real", text, array.array("h", samples.tolist()), gender)
    assert not chosen and len(items) == 60


def generate():
    torch.manual_seed(2026)
    model = torch.package.PackageImporter(str(ROOT / "models/silero/v5_6_ru.pt")).load_pickle("tts_models", "model")
    model.to(torch.device("cpu"))
    rng = torch.Generator().manual_seed(2026)
    pad = array.array("h", [0]) * (RATE // 5)
    tail = pad * 8
    dataset = ([("command", x) for x in COMMANDS] +
               [("wake", name + suffix) for name in NAMES for suffix in ("", ", открой стим")] +
               [("negative", x) for x in NEGATIVES])
    for speaker in ("aidar", "xenia", "eugene", "baya"):
        for group, text in dataset:
            speech = model.apply_tts(text=text.capitalize() + ".", speaker=speaker, sample_rate=48000)
            speech = torch.nn.functional.avg_pool1d(speech.view(1, 1, -1), 3).flatten()
            active = (speech.abs() > speech.abs().max() * 0.01).nonzero().flatten()
            speech = speech[max(0, active[0].item() - 800):active[-1].item() + 801]
            clean = array.array("h", (speech.clamp(-1, 1) * 32767).short().tolist())
            audio = pad + clean + tail
            save(group, text, audio, speaker)
            if group == "command":
                sigma = (speech.square().mean() / 10).sqrt() * 32767
                y = torch.frombuffer(audio, dtype=torch.int16) + torch.randn(len(audio), generator=rng) * sigma
                noisy = array.array("h", y.round().clamp(-32768, 32767).short().tolist())
                save("noise", text, noisy, speaker)
        print(speaker, len(items), flush=True)


if __name__ == "__main__":
    torch.set_num_threads(3)
    items = []
    fleurs()
    generate()
    save("silence", "", array.array("h", [0]) * RATE * 120, "")
    (OUT / "samples.json").write_text(json.dumps(items, ensure_ascii=False, indent=1), encoding="utf-8")
