#!/usr/bin/env python3
"""Generate the launcher icon without external image libraries."""
import math
import struct
import zlib
from pathlib import Path

SIZE = 256
CX = CY = SIZE / 2


def lerp(a, b, t):
    return a + (b - a) * t


def grad(t):
    # #2F7DF6 -> #B07BFF
    return (int(lerp(0x2F, 0xB0, t)), int(lerp(0x7D, 0x7B, t)), int(lerp(0xF6, 0xFF, t)))


def smoothstep(edge0, edge1, x):
    t = max(0.0, min(1.0, (x - edge0) / (edge1 - edge0)))
    return t * t * (3 - 2 * t)


def in_triangle(px, py, a, b, c):
    def sign(p1, p2, p3):
        return (p1[0] - p3[0]) * (p2[1] - p3[1]) - (p2[0] - p3[0]) * (p1[1] - p3[1])
    d1 = sign((px, py), a, b)
    d2 = sign((px, py), b, c)
    d3 = sign((px, py), c, a)
    return not ((d1 < 0 or d2 < 0 or d3 < 0) and (d1 > 0 or d2 > 0 or d3 > 0))


def arc_gap(theta, segments):
    for start, end in segments:
        if start <= theta <= end:
            return True
    return False


def arrowhead(theta, radius, length, width):
    """Triangle at the clockwise end of an arc, pointing along the tangent."""
    x = CX + math.cos(theta) * radius
    y = CY + math.sin(theta) * radius
    tangent = theta + math.pi / 2
    tip = (x + math.cos(tangent) * length, y + math.sin(tangent) * length)
    back = (x - math.cos(tangent) * length * 0.25, y - math.sin(tangent) * length * 0.25)
    normal = theta
    left = (back[0] + math.cos(normal) * width, back[1] + math.sin(normal) * width)
    right = (back[0] - math.cos(normal) * width, back[1] - math.sin(normal) * width)
    return tip, left, right


def rounded_rect_alpha(x, y, left, top, right, bottom, radius):
    qx = min(max(x, left + radius), right - radius)
    qy = min(max(y, top + radius), bottom - radius)
    dist = math.hypot(x - qx, y - qy)
    return 1.0 - smoothstep(radius - 0.5, radius + 0.5, dist)


def render():
    pixels = []
    segments = [(0.20, 2.85), (3.34, 5.99)]  # two arcs with two gaps
    arrow_ends = [(2.85, 1.0), (5.99, 1.0)]
    arrows = []
    for theta, direction in arrow_ends:
        arrows.append(arrowhead(theta, 82, 30 * direction, 16))

    for y in range(SIZE):
        row = []
        for x in range(SIZE):
            px, py = x + 0.5, y + 0.5
            r = math.hypot(px - CX, py - CY)
            theta = math.atan2(py - CY, px - CX) % (2 * math.pi)

            bg = rounded_rect_alpha(px, py, 8, 8, SIZE - 8, SIZE - 8, 54)
            if bg <= 0:
                row.append((0, 0, 0, 0))
                continue

            # base plate + subtle inner glow
            base = (16, 20, 28, int(255 * bg))
            glow = max(0.0, 1.0 - r / 150) * 0.18
            base = (int(16 + 20 * glow), int(20 + 30 * glow), int(28 + 60 * glow), int(255 * bg))

            ring = smoothstep(64, 68, r) * (1 - smoothstep(94, 98, r))
            if ring > 0 and arc_gap(theta, segments):
                t = (math.sin(theta * 1.0) + 1) / 2
                c = grad(t)
                a = int(255 * ring * bg)
                base = (c[0], c[1], c[2], a)

            for tri in arrows:
                if in_triangle(px, py, *tri):
                    c = grad(0.6)
                    base = (c[0], c[1], c[2], int(255 * bg))

            # inner dot
            dot = (1 - smoothstep(10, 12, r)) * bg
            if dot > 0:
                base = (235, 240, 250, int(255 * dot))

            row.append(base)
        pixels.append(row)
    return pixels


def to_png(pixels):
    raw = bytearray()
    for row in pixels:
        raw.append(0)
        for r, g, b, a in row:
            raw.extend((r, g, b, a))

    def chunk(tag, data):
        body = tag + data
        return struct.pack(">I", len(data)) + body + struct.pack(">I", zlib.crc32(body) & 0xFFFFFFFF)

    header = struct.pack(">IIBBBBB", SIZE, SIZE, 8, 6, 0, 0, 0)
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header)
            + chunk(b"IDAT", zlib.compress(bytes(raw), 9)) + chunk(b"IEND", b""))


def main():
    assets = Path(__file__).resolve().parent.parent / "launcher" / "Assets"
    assets.mkdir(parents=True, exist_ok=True)
    png = to_png(render())
    (assets / "icon.png").write_bytes(png)

    ico = struct.pack("<HHH", 0, 1, 1)
    ico += struct.pack("<BBBBHHII", 0, 0, 0, 0, 1, 32, len(png), 22)
    ico += png
    (assets / "app.ico").write_bytes(ico)
    print(f"wrote {assets/'icon.png'} and {assets/'app.ico'}")


if __name__ == "__main__":
    main()
