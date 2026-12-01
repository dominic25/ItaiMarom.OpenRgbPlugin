#!/usr/bin/env python3
"""Reads and writes OpenRGB LED colours over the SDK protocol, to see whether a write sticks.

Used to tell "the plugin's write was ignored" apart from "something repainted the LEDs afterwards":
write one colour, then read the device back over the next few seconds.

    python tools/probe-colours.py --device 0 --color "#00ff00"
"""

from __future__ import annotations

import argparse
import socket
import struct
import sys
import time

MAGIC = b"ORGB"
CLIENT_NAME = "hermes-colour-probe"
PROTOCOL_VERSION = 4


class Cursor:
    def __init__(self, data: bytes, offset: int = 0) -> None:
        self.data = data
        self.offset = offset

    def u16(self) -> int:
        value = struct.unpack_from("<H", self.data, self.offset)[0]
        self.offset += 2
        return value

    def u32(self) -> int:
        value = struct.unpack_from("<I", self.data, self.offset)[0]
        self.offset += 4
        return value

    def i32(self) -> int:
        value = struct.unpack_from("<i", self.data, self.offset)[0]
        self.offset += 4
        return value

    def string(self) -> str:
        length = self.u16()
        raw = self.data[self.offset : self.offset + length]
        self.offset += length
        return raw.split(b"\0", 1)[0].decode("utf-8", "replace")


def read_device(cursor: Cursor, index: int) -> dict:
    _size = cursor.u32()
    device_type = cursor.i32()
    name = cursor.string()
    vendor = cursor.string()
    description = cursor.string()
    version = cursor.string()
    serial = cursor.string()
    location = cursor.string()

    mode_count = cursor.u16()
    active = cursor.i32()
    modes = []
    for _ in range(mode_count):
        mode_name = cursor.string()
        cursor.i32()  # value
        flags = cursor.u32()
        speed_min, speed_max = cursor.u32(), cursor.u32()
        bright_min, bright_max = cursor.u32(), cursor.u32()
        cursor.u32(), cursor.u32()  # colours min/max
        speed = cursor.u32()
        brightness = cursor.u32()
        cursor.u32()  # direction
        cursor.u32()  # colour mode
        colours = [read_colour(cursor) for _ in range(cursor.u16())]
        modes.append(
            {
                "name": mode_name,
                "flags": flags,
                "speed": speed,
                "brightness": brightness,
                "colors": colours,
            }
        )

    zones = []
    for _ in range(cursor.u16()):
        zone_name = cursor.string()
        cursor.u32()  # type
        cursor.u32(), cursor.u32(), cursor.u32()  # leds min/max/count
        matrix = cursor.u16()
        if matrix:
            height, width = cursor.i32(), cursor.i32()
            cursor.offset += height * width * 4
        for _ in range(cursor.u16()):
            cursor.string()
            cursor.u32(), cursor.i32(), cursor.i32()  # segment fields

    leds = []
    for _ in range(cursor.u16()):
        leds.append(cursor.string())
        cursor.u32()

    colours = [read_colour(cursor) for _ in range(cursor.u16())]

    return {
        "index": index,
        "type": device_type,
        "name": name,
        "vendor": vendor,
        "description": description,
        "version": version,
        "serial": serial,
        "location": location,
        "activeMode": active,
        "modes": modes,
        "zoneCount": len(zones),
        "zones": zones,
        "leds": leds,
        "colors": colours,
    }


def read_colour(cursor: Cursor) -> str:
    r, g, b = cursor.data[cursor.offset], cursor.data[cursor.offset + 1], cursor.data[cursor.offset + 2]
    cursor.offset += 4
    return f"#{r:02x}{g:02x}{b:02x}"


class Client:
    def __init__(self, host: str, port: int) -> None:
        self.socket = socket.create_connection((host, port), timeout=5)

    def send(self, packet_id: int, payload: bytes = b"", device: int = 0) -> None:
        header = MAGIC + struct.pack("<III", device, packet_id, len(payload))
        self.socket.sendall(header + payload)

    def receive(self) -> tuple[int, int, bytes]:
        header = self._read_exactly(16)
        _magic, device, packet_id, size = struct.unpack("<4sIII", header)
        return device, packet_id, self._read_exactly(size)

    def _read_exactly(self, count: int) -> bytes:
        chunks = b""
        while len(chunks) < count:
            chunk = self.socket.recv(count - len(chunks))
            if not chunk:
                raise RuntimeError("the server closed the connection")
            chunks += chunk
        return chunks

    def request(self, packet_id: int, payload: bytes = b"", device: int = 0) -> bytes:
        self.send(packet_id, payload, device)
        while True:
            reply_device, reply_id, body = self.receive()
            if reply_id == packet_id:
                return body

    def handshake(self) -> int:
        version = struct.unpack("<I", self.request(40, struct.pack("<I", PROTOCOL_VERSION)))[0]
        self.send(50, CLIENT_NAME.encode() + b"\0")
        return min(version, PROTOCOL_VERSION)

    def devices(self, protocol: int) -> list[dict]:
        count = struct.unpack("<I", self.request(0))[0]
        payload = struct.pack("<I", protocol)
        found = []
        for index in range(count):
            found.append(read_device(Cursor(self.request(1, payload, index)), index))
        return found

    def set_colors(self, device: int, colors: list[str]) -> None:
        rgb = b"".join(bytes.fromhex(c.lstrip("#")) + b"\0" for c in colors)
        payload = struct.pack("<I", 4 + 2 + len(rgb)) + struct.pack("<H", len(colors)) + rgb
        self.send(1050, payload, device)

    def set_mode(self, device: int, mode_index: int, mode: dict) -> None:
        body = bytearray()
        name = mode["name"].encode() + b"\0"
        body += struct.pack("<H", len(name)) + name
        body += struct.pack("<i", 0)  # value
        body += struct.pack("<I", mode["flags"])
        body += struct.pack("<IIII", 0, 100, 0, 100)  # speed/brightness ranges
        body += struct.pack("<II", 0, 0)  # colour min/max
        body += struct.pack("<I", mode["speed"])
        body += struct.pack("<I", mode["brightness"])
        body += struct.pack("<I", 0)  # direction
        body += struct.pack("<I", 0)  # colour mode
        colours = mode["colors"]
        body += struct.pack("<H", len(colours))
        body += b"".join(bytes.fromhex(c.lstrip("#")) + b"\0" for c in colours)
        payload = struct.pack("<I", 4 + 4 + len(body)) + struct.pack("<i", mode_index) + bytes(body)
        self.send(1101, payload, device)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=6742)
    parser.add_argument("--device", type=int, default=-1, help="Device index; -1 lists every device")
    parser.add_argument("--color", default="#00ff00")
    parser.add_argument("--seconds", type=float, default=6.0)
    arguments = parser.parse_args()

    client = Client(arguments.host, arguments.port)
    protocol = client.handshake()
    devices = client.devices(protocol)
    print(f"protocol {protocol}, {len(devices)} device(s)")

    for device in devices:
        active = device["modes"][device["activeMode"]]["name"] if device["modes"] else "-"
        print(f"  [{device['index']}] {device['name']}: active mode {active!r}, {len(device['colors'])} LEDs, first {device['colors'][:2]}")
        print(f"      modes: {[m['name'] for m in device['modes']][:12]}")

    if arguments.device < 0:
        return 0

    target = devices[arguments.device]
    colours = [arguments.color] * len(target["colors"])
    client.set_colors(target["index"], colours)
    print(f"\nwrote {arguments.color} to device {target['index']} ({len(colours)} LEDs)")

    deadline = time.time() + arguments.seconds
    while time.time() < deadline:
        time.sleep(0.5)
        after = client.devices(protocol)[target["index"]]
        active = after["modes"][after["activeMode"]]["name"]
        print(f"  +{time.time() - (deadline - arguments.seconds):.1f}s mode={active!r} colours={after['colors'][:3]}")

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
