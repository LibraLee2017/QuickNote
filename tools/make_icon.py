"""Generate QuickNote.ico (32x32, 32bpp BGRA) with the Python standard library.

Kept in the repo so the icon can be regenerated without any image tooling.
"""
import os
import struct

W = H = 32


def round_rect(x, y, x0, y0, x1, y1, r):
    if x < x0 or x >= x1 or y < y0 or y >= y1:
        return False
    dx = dy = 0
    if x < x0 + r:
        dx = x0 + r - x
    elif x >= x1 - r:
        dx = x - (x1 - r - 1)
    if y < y0 + r:
        dy = y0 + r - y
    elif y >= y1 - r:
        dy = y - (y1 - r - 1)
    return dx * dx + dy * dy <= r * r


def color_at(x, y):
    # BGRA
    if not round_rect(x, y, 1, 1, 31, 31, 9):
        return (0, 0, 0, 0)
    if not round_rect(x, y, 2, 2, 30, 30, 8):
        return (250, 180, 137, 220)          # #89b4fa border
    if round_rect(x, y, 6, 12, 26, 21, 4):
        if (x - 10) ** 2 + (y - 16) ** 2 <= 4:
            return (255, 255, 255, 255)      # white dot
        if round_rect(x, y, 14, 15, 22, 18, 1):
            return (255, 255, 255, 210)      # white bar
        return (250, 180, 137, 255)          # blue capsule
    return (46, 30, 30, 255)                 # #1e1e2e backdrop


def build():
    header = struct.pack('<IiiHHIIiiII', 40, W, H * 2, 1, 32, 0, W * H * 4, 0, 0, 0, 0)
    xor = bytearray()
    for y in range(H - 1, -1, -1):           # bottom-up DIB
        for x in range(W):
            b, g, r, a = color_at(x, y)
            xor += bytes((b, g, r, a))
    and_mask = bytes(H * 4)                  # 1bpp mask, all zero (alpha comes from XOR)
    dib = header + bytes(xor) + and_mask

    directory = struct.pack('<HHH', 0, 1, 1)
    entry = struct.pack('<BBBBHHII', W, H, 0, 0, 1, 32, len(dib), 6 + 16)
    return directory + entry + dib


if __name__ == '__main__':
    target = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))),
                          'QuickNote', 'QuickNote.ico')
    with open(target, 'wb') as f:
        f.write(build())
    print('written:', target, os.path.getsize(target), 'bytes')
