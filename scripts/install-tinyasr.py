"""Install the optional offline recognizer for a local Windows x64 build (Python 3.10+, rustc)."""

import gzip
import hashlib
import json
import os
import shutil
import subprocess
import urllib.request
from pathlib import Path

DEST = Path(__file__).resolve().parents[1] / ".tools/tinyasr"
SOURCE = DEST / "source"
COMMIT = "c2e03f26442ab2e4b9e14c3919a85eede2f86d84"
REVISION = "0b8ad96c026b90e3d47e20fa2b3d7b0c87a68239"
MODELS = {
    "en-ru-uk.tzf": "78ab8bfdf294829dcc804ec9403283bb9ce4e69483ea59812c49ea5934b7ee69",
    "silero_vad.onnx": "f6f4407b41e05e277e7f5cfd9b9ae957b1dfe763c6076a934734c0b448e09b31",
}


def fetch(url):
    with urllib.request.urlopen(url, timeout=120) as response:
        return response.read()


def install_sources():
    # The complete repository includes all language packs. Fetch only the C API and Rust sources.
    cache = DEST / "tree.json"
    if not cache.exists():
        cache.write_bytes(fetch(f"https://api.github.com/repos/dkaraush/tinyasr/git/trees/{COMMIT}?recursive=1"))
    tree = json.loads(cache.read_bytes())
    if tree["sha"] != COMMIT or tree.get("truncated"):
        raise ValueError(f"Unexpected source tree in {cache}")
    for blob in tree["tree"]:
        name = blob["path"]
        if not (name in {"Cargo.toml", "LICENSE"} or name.startswith("src/") and name.endswith(".rs")):
            continue
        path = (SOURCE / name).resolve()
        if not path.is_relative_to(SOURCE.resolve()) or blob["type"] != "blob":
            raise ValueError(name)
        prefix = f'blob {blob["size"]}\0'.encode()
        if path.exists() and hashlib.sha1(prefix + path.read_bytes()).hexdigest() == blob["sha"]:
            continue
        content = fetch(f"https://raw.githubusercontent.com/dkaraush/tinyasr/{COMMIT}/{name}")
        if hashlib.sha1(prefix + content).hexdigest() != blob["sha"]:
            raise ValueError(f"Unexpected source file {name}")
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(content)


def install_models():
    for name, digest in MODELS.items():
        path = DEST / name
        if path.exists() and hashlib.sha256(path.read_bytes()).hexdigest() == digest:
            continue
        data = gzip.decompress(fetch(f"https://huggingface.co/TelegramMessenger/TinyASR/resolve/{REVISION}/models/{name}.gz"))
        if hashlib.sha256(data).hexdigest() != digest:
            raise ValueError(f"Unexpected model {name}")
        path.write_bytes(data)


def build():
    compiler = DEST / "compiler"
    local = compiler / "bin/rustc.exe"
    rustc = str(local) if local.is_file() else shutil.which("rustc")
    if not rustc:
        raise SystemExit("Install Rust x64 (edition 2024) with its linker first.")
    env = dict(os.environ, CARGO_MANIFEST_DIR=str(SOURCE))
    flags = []
    if local.is_file():
        mingw = compiler / "lib/rustlib/x86_64-pc-windows-gnu/bin/self-contained"
        env["PATH"] = os.pathsep.join([str(local.parent), str(mingw), env["PATH"]])
        flags = ["-Clinker=x86_64-w64-mingw32-gcc.exe", "-Clink-self-contained=yes"]
    subprocess.run([rustc, "--edition=2024", "--crate-name=tinyasr", "--crate-type=cdylib",
                    "--cfg", 'feature="std"', "--cfg", 'feature="c-api"', "-Copt-level=3",
                    "-Cpanic=abort", "-Ccodegen-units=1", "-Clto=thin", *flags,
                    "-o", str(DEST / "tinyasr.dll"), "src/lib.rs"], cwd=SOURCE, env=env, check=True)


if __name__ == "__main__":
    DEST.mkdir(parents=True, exist_ok=True)
    install_sources()
    install_models()
    build()
