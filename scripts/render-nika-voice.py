from pathlib import Path
import array
import base64
from contextlib import redirect_stdout
from datetime import date
from functools import lru_cache
import io
import json
import os
import re
import subprocess
import sys
import tempfile
import wave

from num2words import num2words


# Each row gives the short form and the forms used after 1, 2 and 5.
UNITS = {
    "%": ("процент", "процента", "процентов"),
    "°": ("градус", "градуса", "градусов"),
    "₽": ("рубль", "рубля", "рублей"),
    "ч": ("час", "часа", "часов"),
    "мин": ("минута", "минуты", "минут"),
    "сек": ("секунда", "секунды", "секунд"),
    "км": ("километр", "километра", "километров"),
    "кг": ("килограмм", "килограмма", "килограммов"),
    "гб": ("гигабайт", "гигабайта", "гигабайтов"),
    "мб": ("мегабайт", "мегабайта", "мегабайтов"),
}
UNIT_KEYS = {form: key for key, forms in UNITS.items() for form in (key, *forms)}
UNIT_KEYS.update({"минуту": "мин", "секунду": "сек", "руб": "₽"})
UNIT_PATTERN = "|".join(map(re.escape, sorted(UNIT_KEYS, key=len, reverse=True)))
NUMBER = re.compile(
    r"(?<!\w)([+−-]?)(\d{1,3}(?:[ \u00a0\u202f]\d{3})+|\d+)(?:[.,](\d+))?"
    rf"(?:[ \t\u00a0\u202f]*({UNIT_PATTERN})(?![а-яёa-z]))?", re.I)
CELSIUS = re.compile(r"(?<=\d)[ \t\u00a0\u202f]*°\s*[CС]\b", re.I)
DURATION = re.compile(r"\b(?:через|на|за)\s+(?:\d+\s*(?:ч(?:ас(?:а|ов)?)?|мин(?:ут[аыу]?)?)\.?\s+(?:и\s+)?)*$", re.I)
MONTHS = "января февраля марта апреля мая июня июля августа сентября октября ноября декабря".split()


@lru_cache(maxsize=512)
def words(value, gender="m", case="n", ordinal=False):
    spoken = num2words(value, lang="ru", gender=gender, case=case, to="ordinal" if ordinal else "cardinal")
    return spoken.removeprefix("одна ") if spoken.startswith("одна тысяча") else spoken


def digits(raw):
    return " ".join(words(int(digit)) for digit in raw)


def quantity(number, unit, case="n", half=False):
    feminine = unit in ("мин", "сек")
    one = number % 10 == 1 and number % 100 != 11
    few = number % 10 in (2, 3, 4) and not 12 <= number % 100 <= 14
    forms = UNITS[unit]
    if case == "g":
        return words(number, "f" if feminine else "m", "g") + " " + (forms[1] if one else forms[2])
    if half and number == 1:
        return ("полторы " if feminine else "полтора ") + forms[1]
    spoken = words(number, "f" if feminine else "m")
    noun = forms[0 if one else 1 if few else 2]
    if feminine and one and case == "a":
        spoken, noun = spoken.removesuffix("одна") + "одну", noun[:-1] + "у"
    return spoken + (" с половиной " if half else " ") + noun


def read_number(match):
    sign, whole, fraction, suffix = match.groups()
    whole = "".join(whole.split())
    prefix = {"-": "минус ", "−": "минус ", "+": "плюс ", "": ""}[sign]
    fraction = (fraction or "").rstrip("0")
    unit = UNIT_KEYS.get((suffix or "").lower())
    before = match.string[max(0, match.start() - 48):match.start()].lower()
    # Keep leading zeros in codes. Very long identifiers can exceed num2words' range.
    code = len(whole) > 1 and (whole.startswith("0") or re.search(r"\bкод\s*[:№]?\s*$", before))
    if len(whole) > 15 or (code and not fraction and not unit):
        tail = " запятая " + digits(fraction) if fraction else ""
        return prefix + digits(whole) + tail + (" " + UNITS[unit][2] if unit else "")
    number = int(whole)
    case = "n"
    if re.search(r"\b(?:до|от|около|более|менее)\s*$", before):
        case = "g"
    elif unit and (suffix.lower() in ("минуту", "секунду") or DURATION.search(before)):
        case = "a"
    if unit and not number and fraction == "5" and case != "g":
        short = {"%": "полпроцента", "ч": "полчаса", "мин": "полминуты", "сек": "полсекунды"}
        if unit in short:
            return prefix + short[unit]
    if unit and (not fraction or (fraction == "5" and number and case != "g")):
        return prefix + quantity(number, unit, case, half=bool(fraction))
    if fraction:
        # A string preserves leading fractional zeros without float rounding.
        spoken = (words(f"{number}.{fraction}") if len(fraction) <= 3
                  else words(number) + " запятая " + digits(fraction))
        return prefix + spoken + (" " + UNITS[unit][1] if unit else "")
    return prefix + words(number, case=case)


def read_time(match):
    hour, minute, second = match.groups()
    duration = DURATION.search(match.string[max(0, match.start() - 48):match.start()])
    if second is not None or duration:
        parts = [quantity(int(value), unit, "a" if duration else "n") for value, unit in
                 zip((hour, minute, second), ("ч", "мин", "сек")) if value and int(value)]
        if not parts:
            return "ноль секунд" if second else "ноль минут"
        return ", ".join(parts[:-1]) + " и " + parts[-1] if len(parts) > 1 else parts[0]
    if minute == "00":
        if int(hour) == 1:
            return "час ровно"
        return words(int(hour)) + " ровно" if int(hour) else "полночь"
    if not int(hour):
        return "ноль часов " + quantity(int(minute), "мин")
    return words(int(hour)) + (" ноль " if minute.startswith("0") else " ") + words(int(minute))


def read_date(match):
    day, month, year = map(int, match.groups())
    try:
        date(year, month, day)
    except ValueError:
        return match[0]
    today = re.search(r"\b(?:сегодня|завтра|вчера|дата)\s*[:—]?\s*$", match.string[:match.start()], re.I)
    day_name = words(day, gender="n", ordinal=True) if today else words(day, case="g", ordinal=True)
    return f"{day_name} {MONTHS[month - 1]} {words(year, case='g', ordinal=True)} года"


def russian_numbers(text):
    text = CELSIUS.sub("° по Цельсию", text)
    text = re.sub(r"(?<!\w)(\d{1,2})\.(\d{1,2})\.(\d{4})(?!\d)", read_date, text)
    text = re.sub(r"(?<!\w)([01]?\d|2[0-3]):([0-5]\d)(?::([0-5]\d))?(?!\d)", read_time, text)
    text = re.sub(r"\b(\d{4})\s+году\b", lambda m: words(int(m[1]), case="p", ordinal=True) + " году", text)
    text = NUMBER.sub(read_number, text)
    symbols = {"%": "процентов", "+": "плюс", "−": "минус", "=": "равно",
               "×": "умножить на", "÷": "разделить на", "°": "градусов", "№": "номер"}
    return re.sub(r"[%+−=×÷°№]", lambda match: " " + symbols[match[0]] + " ", text)


def english_pcm(text, path):
    command = """
    $ErrorActionPreference = 'Stop'
    Add-Type -AssemblyName System.Speech
    [Console]::InputEncoding = [Text.UTF8Encoding]::new($false)
    $speaker = [System.Speech.Synthesis.SpeechSynthesizer]::new()
    try {
        $voice = $speaker.GetInstalledVoices() | Where-Object {
            $_.Enabled -and $_.VoiceInfo.Culture.TwoLetterISOLanguageName -eq 'en'
        } | Sort-Object { $_.VoiceInfo.Name -ne 'Microsoft Zira Desktop' } | Select-Object -First 1
        if (!$voice) { throw 'No installed English speech voice' }
        $speaker.SelectVoice($voice.VoiceInfo.Name)
        $format = [System.Speech.AudioFormat.SpeechAudioFormatInfo]::new(24000,
            [System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen,
            [System.Speech.AudioFormat.AudioChannel]::Mono)
        $speaker.SetOutputToWaveFile($env:NEKOHELPER_TTS_WAVE, $format)
        $speaker.Speak([Console]::In.ReadToEnd())
    } finally { $speaker.Dispose() }
    """
    subprocess.run(
        ["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", command],
        input=text.replace("%", " percent").encode("utf-8"),
        env={**os.environ, "NEKOHELPER_TTS_WAVE": str(path)},
        check=True,
        creationflags=subprocess.CREATE_NO_WINDOW,
    )
    with wave.open(str(path), "rb") as audio:
        return audio.readframes(audio.getnframes())


@lru_cache(maxsize=1)
def load_model(model_path):
    import torch

    torch.set_num_threads(4)
    importer = torch.package.PackageImporter(str(model_path))
    model = importer.load_pickle("tts_models", "model")
    model.to(torch.device("cpu"))
    return model


def speech_parts(text):
    # A standalone °C belongs with the temperature, not the English voice.
    if not re.search(r"[А-Яа-яЁё]", text) and re.search(r"[A-Za-z]", CELSIUS.sub("", text)):
        return [text]
    text = CELSIUS.sub("° по Цельсию", text)
    return re.split(r"([A-Za-z][A-Za-z0-9'’&-]*(?:[ \t]+[A-Za-z][A-Za-z0-9'’&-]*)*)", text)


def render(text, voice_directory, speaker="xenia"):
    audio = bytearray()
    with tempfile.TemporaryDirectory() as folder:
        for part in speech_parts(text):
            if not re.search(r"[\w%+−=×÷°№]", part):
                continue
            if re.search(r"[A-Za-z]", part):
                audio.extend(english_pcm(part, Path(folder) / "english.wav"))
                continue
            import torch

            model = load_model(voice_directory / "v5_6_ru.pt")
            samples = model.apply_tts(text=russian_numbers(part), speaker=speaker, sample_rate=24000)
            pcm = array.array("h", (samples.clamp(-1, 1) * 32767).to(torch.int16).tolist())
            audio.extend(pcm.tobytes())
    return audio


def write_wave(output, pcm):
    with wave.open(output, "wb") as audio:
        audio.setparams((1, 2, 24000, 0, "NONE", "not compressed"))
        audio.writeframes(pcm)


def style_pcm(pcm, ffmpeg, tempo, pitch):
    import subprocess

    shifted_rate = round(24000 * 2 ** (pitch / 12))
    compensated_tempo = tempo * 24000 / shifted_rate
    return subprocess.run(
        [ffmpeg, "-hide_banner", "-loglevel", "error", "-f", "s16le", "-ar", "24000",
         "-ac", "1", "-i", "pipe:0",
         "-af", f"asetrate={shifted_rate},aresample=24000,atempo={compensated_tempo:.6f}",
         "-f", "s16le", "pipe:1"],
        input=pcm, capture_output=True, check=True, timeout=8,
        creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
    ).stdout


def run_worker(voice_directory):
    with redirect_stdout(sys.stderr):
        render("М? Я слушаю.", voice_directory)
    print("ready", flush=True)
    for line in sys.stdin:
        try:
            with redirect_stdout(sys.stderr):
                request = json.loads(line)
                if isinstance(request, str):
                    pcm = render(request, voice_directory)
                else:
                    pcm = render(request["text"], voice_directory, request["speaker"])
                    if pcm and request.get("ffmpeg"):
                        pcm = style_pcm(pcm, request["ffmpeg"], request["tempo"], request["pitch"])
            if not pcm:
                print("", flush=True)
                continue
            output = io.BytesIO()
            write_wave(output, pcm)
            print(base64.b64encode(output.getvalue()).decode("ascii"), flush=True)
        except Exception as error:
            print(error, file=sys.stderr, flush=True)
            print("", flush=True)


def main():
    if len(sys.argv) == 3 and sys.argv[1] == "--worker":
        run_worker(Path(sys.argv[2]))
        return
    voice_directory = Path(__file__).resolve().parents[1] / "models" / "silero"
    output_path = Path(sys.argv[1]) if len(sys.argv) > 1 else voice_directory / "listening.wav"
    text = sys.stdin.read() if len(sys.argv) > 1 else "М? Я слушаю."
    pcm = render(text, voice_directory)
    write_wave(str(output_path), pcm)


if __name__ == "__main__":
    main()
