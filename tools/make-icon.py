#!/usr/bin/env python3
"""生成应用图标 app.ico（只用标准库）。

用法：python tools/make-icon.py app.ico

图形是一个琥珀色的文件夹，前面有 2x2 的白色小方块，代表“收进文件夹里的图标”。
小尺寸用 32 位 BMP（托盘、资源管理器兼容性最好），大尺寸用 PNG 以控制体积。
"""
import math
import struct
import sys
import zlib

# (x0, y0, x1, y1), 圆角半径, 顶部颜色, 底部颜色, 不透明度；按绘制顺序排列
SHAPES = [
    ((0.06, 0.17, 0.50, 0.55), 0.07, (0xF2, 0x8C, 0x1A), (0xEE, 0x84, 0x12), 1.0),
    ((0.06, 0.28, 0.94, 0.86), 0.07, (0xFB, 0xB5, 0x2C), (0xF0, 0x93, 0x0E), 1.0),
    ((0.06, 0.40, 0.94, 0.86), 0.08, (0xFF, 0xC9, 0x4A), (0xFB, 0xB0, 0x25), 1.0),
]
for _y in (0.52, 0.69):
    for _x in (0.355, 0.525):
        SHAPES.append(((_x, _y, _x + 0.12, _y + 0.12), 0.035, (255, 255, 255), (255, 255, 255), 0.92))


def in_round_rect(x, y, x0, y0, x1, y1, r):
    cx, cy = (x0 + x1) / 2, (y0 + y1) / 2
    qx = abs(x - cx) - ((x1 - x0) / 2 - r)
    qy = abs(y - cy) - ((y1 - y0) / 2 - r)
    return math.hypot(max(qx, 0.0), max(qy, 0.0)) + min(max(qx, qy), 0.0) - r <= 0


def render(size, ss=4):
    """返回 size*size 的直通（非预乘）RGBA 字节。"""
    out = bytearray(size * size * 4)
    total = ss * ss
    for py in range(size):
        y0 = (py + 0.5) / size
        for px in range(size):
            x0 = (px + 0.5) / size
            cov = [0] * len(SHAPES)
            for sy in range(ss):
                y = (py + (sy + 0.5) / ss) / size
                for sx in range(ss):
                    x = (px + (sx + 0.5) / ss) / size
                    for i, (rect, r, _, _, _) in enumerate(SHAPES):
                        if in_round_rect(x, y, *rect, r):
                            cov[i] += 1
            cr = cg = cb = ca = 0.0
            for i, (rect, _, c0, c1, alpha) in enumerate(SHAPES):
                c = cov[i] / total * alpha
                if c <= 0:
                    continue
                t = min(max((y0 - rect[1]) / (rect[3] - rect[1]), 0.0), 1.0)
                col = [c0[k] + (c1[k] - c0[k]) * t for k in range(3)]
                rest = ca * (1 - c)
                cr = col[0] * c + cr * rest
                cg = col[1] * c + cg * rest
                cb = col[2] * c + cb * rest
                ca = c + rest
            o = (py * size + px) * 4
            if ca > 0:
                out[o:o + 4] = bytes((round(cr / ca), round(cg / ca), round(cb / ca), round(ca * 255)))
    return bytes(out)


def png_bytes(rgba, w, h):
    raw = b"".join(b"\x00" + rgba[y * w * 4:(y + 1) * w * 4] for y in range(h))

    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)

    ihdr = struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b"")


def dib_bytes(rgba, w, h):
    xor = bytearray()
    mask = bytearray()
    row_bytes = ((w + 31) // 32) * 4
    for y in range(h - 1, -1, -1):
        row = rgba[y * w * 4:(y + 1) * w * 4]
        mrow = bytearray(row_bytes)
        for x in range(w):
            r, g, b, a = row[x * 4:x * 4 + 4]
            xor += bytes((b, g, r, a))
            if a == 0:
                mrow[x // 8] |= 0x80 >> (x % 8)
        mask += mrow
    header = struct.pack("<IiiHHIIiiII", 40, w, h * 2, 1, 32, 0, len(xor) + len(mask), 0, 0, 0, 0)
    return header + bytes(xor) + bytes(mask)


def main(path):
    entries = []  # (size, bytes)
    for size in (16, 24, 32, 48, 64, 128, 256):
        rgba = render(size)
        data = dib_bytes(rgba, size, size) if size <= 48 else png_bytes(rgba, size, size)
        entries.append((size, data))
        print(f"{size}x{size}: {len(data)} bytes")

    header = struct.pack("<HHH", 0, 1, len(entries))
    offset = len(header) + 16 * len(entries)
    body = bytearray()
    for size, data in entries:
        body += struct.pack("<BBBBHHII", size % 256, size % 256, 0, 0, 1, 32, len(data), offset)
        offset += len(data)
    for _, data in entries:
        body += data
    with open(path, "wb") as f:
        f.write(header + bytes(body))
    print(f"wrote {path} ({offset} bytes)")


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else "app.ico")
