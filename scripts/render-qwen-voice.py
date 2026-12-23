import json
import os
from pathlib import Path
import sys

os.environ["HF_HUB_OFFLINE"] = "1"
os.environ["TRANSFORMERS_OFFLINE"] = "1"

import soundfile
import torch
from qwen_tts import Qwen3TTSModel


def main():
    request = json.load(sys.stdin)
    cuda = torch.cuda.is_available()
    if not cuda:
        torch.set_num_threads(min(6, os.cpu_count() or 1))
    model = Qwen3TTSModel.from_pretrained(
        request["model"], device_map="cuda:0" if cuda else "cpu",
        dtype=torch.bfloat16 if cuda else torch.float32, attn_implementation="sdpa",
    )
    with torch.inference_mode():
        prompt = model.create_voice_clone_prompt(
            ref_audio=request["reference"], ref_text=request["transcript"]
        )
        for phrase in request["phrases"]:
            destination = Path(phrase["path"])
            if destination.exists():
                continue
            torch.manual_seed(42)
            audio, rate = model.generate_voice_clone(
                text=phrase["text"], language=request["language"],
                voice_clone_prompt=prompt, max_new_tokens=1536,
            )
            if len(audio) != 1 or len(audio[0]) == 0:
                raise RuntimeError("Qwen returned empty audio.")
            temporary = destination.with_suffix(".tmp")
            soundfile.write(temporary, audio[0], rate, format="WAV", subtype="PCM_16")
            temporary.replace(destination)


if __name__ == "__main__":
    main()
