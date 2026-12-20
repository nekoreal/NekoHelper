from pathlib import Path
import array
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


def render(text, voice_directory):
    if re.search(r"[A-Za-z]", text) and not re.search(r"[А-Яа-яЁё]", text):
        parts = [text]
    else:
        parts = re.split(r"([A-Za-z][A-Za-z0-9'’&-]*(?:[ \t]+[A-Za-z][A-Za-z0-9'’&-]*)*)", text)
    model = None
    audio = bytearray()
    with tempfile.TemporaryDirectory() as folder:
        for part in parts:
            if not re.search(r"[\w%+−=×÷°№]", part):
                continue
            if re.search(r"[A-Za-z]", part):
                audio.extend(english_pcm(part, Path(folder) / "english.wav"))
                continue
            if model is None:
                import torch

                torch.set_num_threads(4)
                importer = torch.package.PackageImporter(str(voice_directory / "v5_6_ru.pt"))
                model = importer.load_pickle("tts_models", "model")
                model.to(torch.device("cpu"))
            samples = model.apply_tts(text=russian_numbers(part), speaker="xenia", sample_rate=24000)
            pcm = array.array("h", (samples.clamp(-1, 1) * 32767).to(torch.int16).tolist())
            audio.extend(pcm.tobytes())
    return audio


def main():
    voice_directory = Path(__file__).resolve().parents[1] / "models" / "silero"
    output_path = Path(sys.argv[1]) if len(sys.argv) > 1 else voice_directory / "listening.wav"
    text = sys.stdin.read() if len(sys.argv) > 1 else "М? Я слушаю."
    pcm = render(text, voice_directory)
    with wave.open(str(output_path), "wb") as output:
        output.setparams((1, 2, 24000, 0, "NONE", "not compressed"))
        output.writeframes(pcm)


if __name__ == "__main__":
    main()
