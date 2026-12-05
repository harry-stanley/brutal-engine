"""Writes the PNG filter fixtures next to this file (README.md lists them).

A reference encoder independent of the C# decoder and of the test-side encoder: each row is filtered with the
filter type the file names, written from the PNG specification (section 9.2), compressed with Python's zlib and
framed into chunks with zlib's CRC-32. Each file is then decoded with Pillow (a third, independent decoder), which
must give back exactly the pixels below. Run: python3 -I make_fixtures.py (needs Pillow).
"""

import os
import struct
import sys
import zlib

from PIL import Image


def pixel(x, y, c):
    # The tests compute the same formula (PngDecoderTests.FixturePixel).
    return (x * 41 + y * 73 + c * 101 + x * y * 29 + (x ^ y) * 17) & 0xFF


def paeth(a, b, c):
    p = a + b - c
    pa, pb, pc = abs(p - a), abs(p - b), abs(p - c)
    if pa <= pb and pa <= pc:
        return a
    return b if pb <= pc else c


def filter_row(kind, raw, prior, bpp):
    out = bytearray([kind])
    for i, value in enumerate(raw):
        a = raw[i - bpp] if i >= bpp else 0
        b = prior[i]
        c = prior[i - bpp] if i >= bpp else 0
        predictor = [0, a, b, (a + b) // 2, paeth(a, b, c)][kind]
        out.append((value - predictor) & 0xFF)
    return out


def chunk(kind, data):
    return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))


def write(name, width, height, channels, filters):
    rows = [bytes(pixel(x, y, c) for x in range(width) for c in range(channels)) for y in range(height)]
    filtered = bytearray()
    prior = bytes(width * channels)
    for y, raw in enumerate(rows):
        filtered += filter_row(filters[y % len(filters)], raw, prior, channels)
        prior = raw
    colour_type = 6 if channels == 4 else 2
    ihdr = struct.pack(">IIBBBBB", width, height, 8, colour_type, 0, 0, 0)
    png = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", zlib.compress(bytes(filtered), 9)) + chunk(b"IEND", b"")
    path = os.path.join(os.path.dirname(os.path.abspath(__file__)), name)
    with open(path, "wb") as file:
        file.write(png)
    with Image.open(path) as image:
        if image.tobytes() != b"".join(rows):
            sys.exit(name + ": Pillow decodes other pixels")


for kind in range(5):
    write("filter-%d-rgba.png" % kind, 7, 5, 4, [kind])
write("mixed-rgb.png", 7, 8, 3, [4, 3, 2, 1, 0, 4, 3, 1])
