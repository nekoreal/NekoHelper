import asyncio
import json
import sys

from shazamio import Shazam


async def recognize():
    audio = sys.stdin.buffer.read()
    if not audio:
        return None
    async with Shazam() as shazam:
        result = await asyncio.wait_for(shazam.recognize(audio), timeout=15)
    track = result.get("track") or {}
    if not track.get("title"):
        return None
    images = track.get("images") or {}
    return {
        "Title": track["title"],
        "Artist": track.get("subtitle") or "",
        "Cover": images.get("coverart"),
        "LargeCover": images.get("coverarthq"),
    }


if __name__ == "__main__":
    try:
        print(json.dumps(asyncio.run(recognize())))
    except Exception as error:
        print(f"{type(error).__name__}: {error}", file=sys.stderr)
        sys.exit(1)
