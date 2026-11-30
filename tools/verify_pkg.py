#!/usr/bin/env python3
"""Independent checker for debug PS3 PKG files produced by PS3 Disc to PKG.

usage: python verify_pkg.py <file.pkg> [--compare <PS3_GAME folder>]

Re-implements the debug PKG format (as documented by PSL1GHT's pkg.py) in pure
Python: checks header/metadata digests, decrypts the item table and optionally
compares every file with the original PS3_GAME folder.
"""
import hashlib, os, struct, sys

def ctx(key):
    return bytearray(key[0:8] + key[0:8] + key[8:16] + key[8:16] + b"\0" * 0x20)

def crypt(key, data, first_block=0):
    c = ctx(key); out = bytearray(len(data))
    for b in range((len(data) + 15) // 16):
        c[0x38:0x40] = struct.pack(">Q", (first_block + b) & 0xFFFFFFFFFFFFFFFF)
        h = hashlib.sha1(bytes(c)).digest()
        for i in range(min(16, len(data) - b * 16)):
            out[b * 16 + i] = data[b * 16 + i] ^ h[i]
    return bytes(out)

def read_dec(f, key, data_off, off, size):
    """Decrypt `size` bytes at data offset `off` (handles unaligned starts)."""
    start = off & ~15
    f.seek(data_off + start)
    raw = f.read(size + (off - start))
    return crypt(key, raw, start // 16)[off - start:]

def main():
    path = sys.argv[1]
    cmp_dir = sys.argv[sys.argv.index("--compare") + 1] if "--compare" in sys.argv else None
    errors = 0
    with open(path, "rb") as f:
        hdr = f.read(0x80)
        magic, typ, meta_off, meta_cnt, hsize, items = struct.unpack(">IIIIII", hdr[:0x18])
        pkg_size, data_off, data_size = struct.unpack(">QQQ", hdr[0x18:0x30])
        cid = hdr[0x30:0x60].rstrip(b"\0").decode()
        qa = hdr[0x60:0x70]
        assert magic == 0x7F504B47, "bad magic"
        assert typ == 1, "not a debug PS3 package"
        print(f"content id : {cid}\nitems      : {items}\ndata       : {data_size} bytes @ 0x{data_off:x}")
        if os.path.getsize(path) != pkg_size: print("ERROR: file size != header size"); errors += 1
        hsha = f.read(0x10)
        if hsha != hashlib.sha1(hdr).digest()[3:19]: print("ERROR: header digest"); errors += 1
        enc2 = f.read(0x30)
        f.seek(meta_off); meta = f.read(0x40)
        msha = f.read(0x10); menc = f.read(0x30)
        if msha != hashlib.sha1(meta).digest()[3:19]: print("ERROR: metadata digest"); errors += 1
        if menc != crypt(msha, b"\0" * 0x30): print("ERROR: metadata pad"); errors += 1
        if enc2 != crypt(hsha, menc): print("ERROR: header pad"); errors += 1
        lic = crypt(qa, hdr[0x70:0x80], 0xFFFFFFFFFFFFFFFF)
        if lic != b"\0" * 16: print("ERROR: k-licensee"); errors += 1
        drm, ctype, flags = struct.unpack(">I", meta[8:12])[0], struct.unpack(">I", meta[20:24])[0], struct.unpack(">I", meta[32:36])[0]
        print(f"drm type   : {drm} (3 = free)\ncontent    : {ctype} (5 = game exec)\nflags      : 0x{flags:x}")

        table = read_dec(f, qa, data_off, 0, 0x20 * items)
        total = 0
        for i in range(items):
            noff, nlen, doff, dsize, fl, _ = struct.unpack(">IIQQII", table[i * 0x20:(i + 1) * 0x20])
            name = read_dec(f, qa, data_off, noff, nlen).decode()
            kind = {1: "npdrm", 3: "file ", 4: "dir  "}.get(fl & 0xFF, "???  ")
            print(f"  {kind} {dsize:>12}  {name}")
            if fl & 0xFF != 4:
                total += dsize
                if doff + dsize > data_size: print("ERROR: item outside data area"); errors += 1
                if cmp_dir:
                    src = os.path.join(cmp_dir, name)
                    if os.path.basename(name) == "PARAM.SFO":
                        continue  # intentionally patched
                    h1 = hashlib.sha256(); pos = 0
                    while pos < dsize:
                        n = min(1 << 20, dsize - pos)
                        h1.update(read_dec(f, qa, data_off, doff + pos, n)); pos += n
                    h2 = hashlib.sha256(open(src, "rb").read()).digest()
                    if h1.digest() != h2: print(f"ERROR: content mismatch {name}"); errors += 1
    print(f"total file data: {total} bytes")
    print("RESULT:", "OK" if errors == 0 else f"{errors} error(s)")
    sys.exit(1 if errors else 0)

if __name__ == "__main__":
    main()
