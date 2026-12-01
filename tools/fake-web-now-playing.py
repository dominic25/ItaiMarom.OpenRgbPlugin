#!/usr/bin/env python3
"""Feeds the built-in Web Now Playing integration a fake player, so album-art sync can be tested on a
machine with no desktop player.

The host listens on 127.0.0.1:8698 (WebNowPlayingServer.DefaultPort) and sends the adapter handshake
first. A local process that sends no Origin header is allowed in, which is how this connects. Every
message after that is "<type> <id> <fields>" where fields are 26 pipe-separated values (\x01 means a
real empty string, an empty field leaves the previous value alone). A binary message is
uint32-little-endian player id followed by the image bytes - that is what the host turns into the
album colour a consumer polls.

    python tools/fake-web-now-playing.py                     # rotate a colour every 6 seconds
    python tools/fake-web-now-playing.py --colour ff2d95     # hold one colour
"""

from __future__ import annotations

import argparse
import asyncio
import io
import struct

import websockets
from PIL import Image

ENDPOINT = "ws://127.0.0.1:8698"
PLAYER_ID = 4242
EMPTY = "\u0001"

COLOURS = ["ff2d95", "ff9500", "34c759", "00c7be", "0a84ff", "af52de"]


def cover(hex_colour: str) -> bytes:
    """A solid 64x64 PNG, which the host reduces to exactly that colour."""
    rgb = tuple(int(hex_colour[index:index + 2], 16) for index in (0, 2, 4))
    buffer = io.BytesIO()
    Image.new("RGB", (64, 64), rgb).save(buffer, format="PNG", optimize=True)
    return buffer.getvalue()


def fields(name: str, colour: str, position: int = 0) -> str:
    values = [
        str(1),               # 0  port id
        "Firefox",            # 1  player name
        f"Ambient test - {name}",  # 2  title
        "Macro Deck",         # 3  artists
        "Test covers",        # 4  album name
        "https://example.invalid/cover.png",  # 5  cover source
        "0",                  # 6  state: 0 is playing
        str(position),        # 7  position in ms
        "30000",              # 8  duration in ms
        "80",                 # 9  volume
        EMPTY,                # 10 rating
        "1",                  # 11 repeat: none
        "0",                  # 12 shuffle
        "1",                  # 13 rating system
        "1",                  # 14 available repeat
        "1", "0", "1",        # 15-17 can set state, skip previous, skip next
        "1", "1", "0", "1", "0",  # 18-22 position, volume, rating, repeat, shuffle
        "0", "0", "0",        # 23-25 created, updated, active timestamps
    ]
    assert len(values) == 26, len(values)
    return "|".join(values)


async def run(colour: str | None, seconds: float) -> None:
    async with websockets.connect(ENDPOINT, max_size=8 * 1024 * 1024) as socket:
        try:
            handshake = await asyncio.wait_for(socket.recv(), timeout=5)
        except asyncio.TimeoutError:
            handshake = "(no handshake)"
        print(f"connected, host handshake: {handshake}")

        index = 0
        while True:
            active = colour or COLOURS[index % len(COLOURS)]
            name = f"#{active}"
            message = f"0 {PLAYER_ID} {fields(name, active)}"
            await socket.send(message)
            await socket.send(struct.pack("<I", PLAYER_ID) + cover(active))
            print(f"sent a player whose cover is #{active}")

            index += 1
            await asyncio.sleep(seconds)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--colour", help="hold one colour (hex, no #) instead of rotating")
    parser.add_argument("--seconds", type=float, default=6.0, help="how long each colour stays")
    arguments = parser.parse_args()

    try:
        asyncio.run(run(arguments.colour, arguments.seconds))
    except KeyboardInterrupt:
        print("\nstopped")


if __name__ == "__main__":
    main()
