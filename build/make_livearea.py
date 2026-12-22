#!/usr/bin/env python3
"""LiveArea set for the Charlie Murder Vita rebuild, drawn here (no game or third-party art):
icon0.png 128x128, bg.png 840x500, startup.png 280x158 (8-bit indexed PNGs) + template.xml.
Usage: make_livearea.py <out_dir>"""
import os, struct, sys, zlib

PAL = bytes([20, 14, 16,  178, 28, 36,  236, 228, 214])  # ink, red, paper

# 5x7 block font, only the letters we need
FONT = {
    'C': ["01111", "10000", "10000", "10000", "10000", "10000", "01111"],
    'M': ["10001", "11011", "10101", "10101", "10001", "10001", "10001"],
    'V': ["10001", "10001", "10001", "10001", "01010", "01010", "00100"],
    'I': ["11111", "00100", "00100", "00100", "00100", "00100", "11111"],
    'T': ["11111", "00100", "00100", "00100", "00100", "00100", "00100"],
    'A': ["01110", "10001", "10001", "11111", "10001", "10001", "10001"],
    ' ': ["00000"] * 7,
}


def canvas(w, h, c=0):
    return [bytearray([c] * w) for _ in range(h)]


def text(img, s, x0, y0, scale, color):
    x = x0
    for ch in s:
        g = FONT[ch]
        for gy, row in enumerate(g):
            for gx, bit in enumerate(row):
                if bit == '1':
                    for yy in range(scale):
                        for xx in range(scale):
                            img[y0 + gy * scale + yy][x + gx * scale + xx] = color
        x += 6 * scale


def text_width(s, scale):
    return (6 * len(s) - 1) * scale


def frame(img, color, t):
    h, w = len(img), len(img[0])
    for y in range(h):
        for x in range(w):
            if x < t or y < t or x >= w - t or y >= h - t:
                img[y][x] = color


def png(path, img):
    h, w = len(img), len(img[0])
    raw = b''.join(b'\x00' + bytes(r) for r in img)

    def chunk(t, d):
        return struct.pack('>I', len(d)) + t + d + struct.pack('>I', zlib.crc32(t + d) & 0xffffffff)
    data = b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', w, h, 8, 3, 0, 0, 0)) + chunk(b'PLTE', PAL) \
        + chunk(b'IDAT', zlib.compress(raw, 9)) + chunk(b'IEND', b'')
    with open(path, 'wb') as f:
        f.write(data)


def centered(w, h, lines, border):
    img = canvas(w, h, 0)
    frame(img, 1, border)
    total = sum(7 * s for _, s, _ in lines) + 10 * (len(lines) - 1)
    y = (h - total) // 2
    for s, scale, color in lines:
        text(img, s, (w - text_width(s, scale)) // 2, y, scale, color)
        y += 7 * scale + 10
    return img


out = sys.argv[1]
os.makedirs(os.path.join(out, 'livearea', 'contents'), exist_ok=True)
# the images made from the game's own art by make_livearea_art.py (kept outside the repository), when present
ART = os.environ.get('CM_LIVEAREA_ART', os.path.expanduser('~/cm-work/livearea'))
if all(os.path.isfile(os.path.join(ART, n)) for n in ('icon0.png', 'bg.png', 'startup.png')):
    import shutil
    shutil.copyfile(os.path.join(ART, 'icon0.png'), os.path.join(out, 'icon0.png'))
    shutil.copyfile(os.path.join(ART, 'bg.png'), os.path.join(out, 'livearea', 'contents', 'bg.png'))
    shutil.copyfile(os.path.join(ART, 'startup.png'), os.path.join(out, 'livearea', 'contents', 'startup.png'))
else:
    png(os.path.join(out, 'icon0.png'), centered(128, 128, [("CM", 8, 2), ("VITA", 3, 1)], 4))
    png(os.path.join(out, 'livearea', 'contents', 'bg.png'), centered(840, 500, [("CM", 24, 1)], 0))
    png(os.path.join(out, 'livearea', 'contents', 'startup.png'), centered(280, 158, [("CM", 6, 2), ("VITA", 3, 2)], 3))
with open(os.path.join(out, 'livearea', 'contents', 'template.xml'), 'w') as f:
    f.write('<?xml version="1.0" encoding="utf-8"?>\n'
            '<livearea style="a1" format-ver="01.00" content-rev="1">\n'
            '  <livearea-background>\n    <image>bg.png</image>\n  </livearea-background>\n'
            '  <gate>\n    <startup-image>startup.png</startup-image>\n  </gate>\n'
            '</livearea>\n')
print("livearea set written to", out)
