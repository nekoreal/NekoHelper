from pathlib import Path
import array
import base64
from contextlib import redirect_stdout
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


def russian_numbers(text):
    def read_number(match):
        raw = match[1].replace("−", "-")
        whole, separator, fraction = raw.replace(",", ".").partition(".")
        number = int(whole)
        spoken = num2words(number, lang="ru")
        if separator:
            if raw.startswith("-") and number == 0:
                spoken = "минус " + spoken
            spoken += " запятая " + " ".join(num2words(int(digit), lang="ru") for digit in fraction)
        if match[2]:
            last, last_two = abs(number) % 10, abs(number) % 100
            noun = "процента" if separator else (
                "процент" if last == 1 and last_two != 11 else
                "процента" if last in (2, 3, 4) and not 12 <= last_two <= 14 else "процентов"
            )
            spoken += " " + noun
        return spoken

    text = re.sub(r"(?<!\w)([−-]?\d+(?:[.,]\d+)?)(\s*%)?", read_number, text)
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


def render(text, voice_directory, speaker="xenia"):
    if re.search(r"[A-Za-z]", text) and not re.search(r"[А-Яа-яЁё]", text):
        parts = [text]
    else:
        parts = re.split(r"([A-Za-z][A-Za-z0-9'’&-]*(?:[ \t]+[A-Za-z][A-Za-z0-9'’&-]*)*)", text)
    audio = bytearray()
    with tempfile.TemporaryDirectory() as folder:
        for part in parts:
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
