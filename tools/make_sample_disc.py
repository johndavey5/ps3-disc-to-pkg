#!/usr/bin/env python3
"""Create a small fake PS3 disc folder (decrypted JB layout) for testing / screenshots.

usage: python make_sample_disc.py <output-dir> [--big-mb N]
The generated game is NOT a real game: EBOOT.BIN only carries a SELF magic header.
"""
import os, struct, sys
from PIL import Image, ImageDraw, ImageFont

def sfo(entries):
    # entries: list of (key, value) ; str -> utf8 (fmt 0x0204), int -> int32 (0x0404)
    entries = sorted(entries, key=lambda e: e[0])
    keys = b""; koffs = []
    for k, _ in entries:
        koffs.append(len(keys)); keys += k.encode() + b"\0"
    while len(keys) % 4: keys += b"\0"
    data = b""; idx = b""
    for (k, v), ko in zip(entries, koffs):
        if isinstance(v, int):
            raw, fmt, mx = struct.pack("<i", v), 0x0404, 4
        else:
            raw, fmt = v.encode() + b"\0", 0x0204
            mx = {"TITLE": 128, "TITLE_ID": 16, "CATEGORY": 4, "VERSION": 8, "APP_VER": 8, "PS3_SYSTEM_VER": 8, "LICENSE": 512}.get(k, (len(raw) + 3) & ~3)
        idx += struct.pack("<HHIII", ko, fmt, len(raw), mx, len(data))
        data += raw + b"\0" * (mx - len(raw))
    kstart = 20 + 16 * len(entries)
    return struct.pack("<IIIII", 0x46535000, 0x0101, kstart, kstart + len(keys), len(entries)) + idx + keys + data

def icon(path, w, h, title, sub):
    img = Image.new("RGB", (w, h))
    d = ImageDraw.Draw(img)
    for y in range(h):
        t = y / h
        d.line([(0, y), (w, y)], fill=(int(20 + 60 * t), int(40 + 20 * t), int(120 + 100 * (1 - t))))
    for i in range(0, w, 24):
        d.line([(i, h), (i + h, 0)], fill=(70, 90, 200), width=1)
    try:
        f1 = ImageFont.truetype("DejaVuSans-Bold.ttf", int(h * 0.2)); f2 = ImageFont.truetype("DejaVuSans.ttf", int(h * 0.1))
    except OSError:
        f1 = f2 = ImageFont.load_default()
    d.text((w * 0.06, h * 0.30), title, font=f1, fill=(255, 255, 255))
    d.text((w * 0.06, h * 0.58), sub, font=f2, fill=(190, 210, 255))
    img.save(path)

def main():
    out = sys.argv[1]
    big = int(sys.argv[sys.argv.index("--big-mb") + 1]) if "--big-mb" in sys.argv else 64
    g = os.path.join(out, "PS3_GAME")
    os.makedirs(os.path.join(g, "USRDIR", "data"), exist_ok=True)
    os.makedirs(os.path.join(g, "TROPDIR"), exist_ok=True)
    # PS3_DISC.SFB: magic, version, entry table at 0x20 (key[0x10], offset, length), data at 0x200
    sfb = bytearray(0x300)
    sfb[0:8] = b".SFB" + struct.pack(">I", 0x00010000)
    sfb[0x20:0x40] = b"HYBRID_FLAG".ljust(0x10, b"\0") + struct.pack(">II", 0x200, 0x10) + b"\0" * 8
    sfb[0x40:0x60] = b"TITLE_ID".ljust(0x10, b"\0") + struct.pack(">II", 0x210, 0x0A) + b"\0" * 8
    sfb[0x200:0x201] = b"g"
    sfb[0x210:0x21A] = b"BLES-99999"
    open(os.path.join(out, "PS3_DISC.SFB"), "wb").write(bytes(sfb))
    open(os.path.join(g, "PARAM.SFO"), "wb").write(sfo([
        ("APP_VER", "01.00"), ("ATTRIBUTE", 32), ("BOOTABLE", 1), ("CATEGORY", "DG"),
        ("LICENSE", "Sample data for testing only."), ("PARENTAL_LEVEL", 3), ("PS3_SYSTEM_VER", "03.4100"),
        ("RESOLUTION", 63), ("SOUND_FORMAT", 1), ("TITLE", "Homebrew Racer Demo"), ("TITLE_ID", "BLES99999"),
        ("VERSION", "01.00")]))
    icon(os.path.join(g, "ICON0.PNG"), 320, 176, "HOMEBREW", "RACER DEMO")
    icon(os.path.join(g, "PIC1.PNG"), 1280, 720, "Homebrew Racer", "sample disc for PS3 Disc to PKG")
    # Fake SELF header: magic, version 2, key rev, header type 1, ... app info at 0x70, self type 4 (disc app)
    eboot = bytearray(os.urandom(256 * 1024))
    eboot[0:16] = b"SCE\0" + struct.pack(">IHHI", 2, 0, 1, 0x200)
    eboot[0x28:0x30] = struct.pack(">Q", 0x70)
    eboot[0x7C:0x80] = struct.pack(">I", 4)
    open(os.path.join(g, "USRDIR", "EBOOT.BIN"), "wb").write(eboot)
    for i in range(12):
        open(os.path.join(g, "USRDIR", "data", f"level{i:02d}.dat"), "wb").write(os.urandom(37 * 1024 + i * 13))
    with open(os.path.join(g, "USRDIR", "data", "assets.psarc"), "wb") as f:
        for _ in range(big):
            f.write(os.urandom(1024 * 1024))
    open(os.path.join(g, "TROPDIR", "readme.txt"), "w").write("trophy placeholder\n")
    print("sample disc written to", out)

if __name__ == "__main__":
    main()
