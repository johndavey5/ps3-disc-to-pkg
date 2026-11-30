#!/usr/bin/env python3
"""Turn a plain test ISO into an *encrypted PS3-style* ISO for testing disc decryption.

usage: python make_encrypted_test_iso.py <plain.iso> <out.iso> [--key HEX32]

Writes <out.iso>, <TITLEID>.dkey and <TITLEID>.ird next to it. Layout matches real PS3 discs:
sector 0 holds the region map (u32 BE plain-region count, then BE (start, inclusive end)
pairs from 0x08); every sector between plain regions is AES-128-CBC encrypted with the
disc key, IV = sector number (big endian, last 4 bytes). The file system stays plain.
"""
import gzip, os, re, struct, sys
from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes

S = 2048
D1_KEY = bytes.fromhex("380BCF0B53455B3C7817AB4FA3BA90ED")
D1_IV = bytes.fromhex("69474772AF6FDAB342743AA50CCA90E0")

def walk(img, lba, size, out, depth=0):
    data = img[lba * S: lba * S + size]; pos = 0
    while pos < len(data):
        n = data[pos]
        if n == 0:
            pos = (pos // S + 1) * S; continue
        rec = data[pos:pos + n]; pos += n
        ext, ln, flags, nl = struct.unpack_from("<I", rec, 2)[0], struct.unpack_from("<I", rec, 10)[0], rec[25], rec[32]
        name = rec[33:33 + nl]
        if name in (b"\0", b"\1"): continue
        if flags & 2:
            if depth < 16: walk(img, ext, ln, out, depth + 1)
        elif ln > 0:
            out.append(ext)

def main():
    src, dst = sys.argv[1], sys.argv[2]
    key = bytes.fromhex(sys.argv[sys.argv.index("--key") + 1]) if "--key" in sys.argv else os.urandom(16)
    img = bytearray(open(src, "rb").read())
    total = struct.unpack_from("<I", img, 16 * S + 80)[0]
    root = img[16 * S + 156: 16 * S + 190]
    files = []
    walk(img, struct.unpack_from("<I", root, 2)[0], struct.unpack_from("<I", root, 10)[0], files)
    first = min(files)
    enc_start, enc_end = first, total - 2           # [enc_start, enc_end] encrypted, inclusive
    sec0 = struct.pack(">II", 2, 0) + struct.pack(">II", 0, enc_start - 1) + struct.pack(">II", enc_end + 1, total - 1)
    img[0:len(sec0)] = sec0
    for s in range(enc_start, enc_end + 1):
        iv = b"\0" * 12 + struct.pack(">I", s)
        enc = Cipher(algorithms.AES(key), modes.CBC(iv)).encryptor()
        img[s * S:(s + 1) * S] = enc.update(bytes(img[s * S:(s + 1) * S])) + enc.finalize()
    open(dst, "wb").write(img)

    tid = sys.argv[sys.argv.index("--title-id") + 1] if "--title-id" in sys.argv else "BLES99999"
    out_dir = os.path.dirname(os.path.abspath(dst))
    open(os.path.join(out_dir, tid + ".dkey"), "w").write(key.hex().upper() + "\n")
    dec = Cipher(algorithms.AES(D1_KEY), modes.CBC(D1_IV)).decryptor()
    data1 = dec.update(key) + dec.finalize()
    title = b"Encrypted Test Disc"
    ird = (b"3IRD" + bytes([9]) + tid.encode() + bytes([len(title)]) + title + b"4.21" + b"01.00" + b"01.00"
           + struct.pack("<i", 0) + struct.pack("<i", 0) + bytes([0]) + struct.pack("<i", 0)
           + struct.pack("<HH", 0, 0) + b"\0" * 0x73 + data1 + b"\0" * 16 + struct.pack("<I", 0) + struct.pack("<I", 0))
    open(os.path.join(out_dir, tid + ".ird"), "wb").write(gzip.compress(ird))
    print(f"encrypted sectors {enc_start}..{enc_end} of {total}; key {key.hex().upper()}; wrote {tid}.dkey / {tid}.ird")

if __name__ == "__main__":
    main()
