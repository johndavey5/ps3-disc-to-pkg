#!/usr/bin/env python3
"""Build a fake PS3 update server for testing the "update before converting" feature.

usage: python make_test_updates.py <sample disc dir> <server dir> <base url>

Creates, in <server dir>:
  <TITLEID>/<TITLEID>-ver.xml          update list (same format as Sony's)
  pkg/<CONTENTID>-A0101-V0100-PE.pkg   official-format (retail, AES-128-CTR) update packages
  expected/PS3_GAME/...                what the merged game should contain
Point the app at it with PS3D2P_UPDATE_BASE=<base url>.
"""
import hashlib, os, shutil, struct, sys
from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes

KEY = bytes.fromhex("2E7B71D7C9C9A14EA3221F188828B8F8")
TID = "BLES99999"

def sfo(entries):
    entries = sorted(entries); keys = b""; ko = []
    for k, _ in entries: ko.append(len(keys)); keys += k.encode() + b"\0"
    while len(keys) % 4: keys += b"\0"
    data = b""; idx = b""
    for (k, v), o in zip(entries, ko):
        raw = v.encode() + b"\0"; mx = (len(raw) + 3) & ~3
        idx += struct.pack("<HHIII", o, 0x0204, len(raw), mx, len(data)); data += raw.ljust(mx, b"\0")
    ks = 20 + 16 * len(entries)
    return struct.pack("<IIIII", 0x46535000, 0x0101, ks, ks + len(keys), len(entries)) + idx + keys + data

def npdrm_eboot(seed):
    b = bytearray(hashlib.sha256(seed).digest() * 4096)
    b[0:16] = b"SCE\0" + struct.pack(">IHHI", 2, 0, 1, 0x200)
    b[0x28:0x30] = struct.pack(">Q", 0x70); b[0x7C:0x80] = struct.pack(">I", 8)
    return bytes(b)

def retail_pkg(content_id, items):
    a16 = lambda v: (v + 15) & ~15
    off = 0x20 * len(items); noffs = []
    for n, _ in items: noffs.append(off); off += a16(len(n.encode()))
    doffs = []
    for _, d in items: doffs.append(off); off += a16(len(d or b""))
    data = bytearray(off)
    for i, (n, d) in enumerate(items):
        flags = 0x80000004 if d is None else 0x80000003
        data[i*0x20:(i+1)*0x20] = struct.pack(">IIQQII", noffs[i], len(n.encode()), doffs[i], len(d or b""), flags, 0)
        data[noffs[i]:noffs[i]+len(n.encode())] = n.encode()
        if d: data[doffs[i]:doffs[i]+len(d)] = d
    iv = os.urandom(16)
    enc = Cipher(algorithms.AES(KEY), modes.CTR(iv)).encryptor()
    body = enc.update(bytes(data)) + enc.finalize()
    hdr = bytearray(0xC0)
    hdr[0:8] = struct.pack(">IHH", 0x7F504B47, 0x8000, 1)
    hdr[0x14:0x18] = struct.pack(">I", len(items))
    hdr[0x18:0x30] = struct.pack(">QQQ", 0xC0 + len(body) + 0x60, 0xC0, len(body))
    hdr[0x30:0x30+len(content_id)] = content_id.encode(); hdr[0x70:0x80] = iv
    pkg = bytes(hdr) + body
    return pkg + hashlib.sha1(pkg).digest() + b"\0" * 0x4c   # footer: SHA-1 of everything before it

def main():
    disc, out, base = sys.argv[1], sys.argv[2], sys.argv[3].rstrip("/")
    os.makedirs(os.path.join(out, "pkg"), exist_ok=True); os.makedirs(os.path.join(out, TID), exist_ok=True)
    exp = os.path.join(out, "expected", "PS3_GAME")
    if os.path.exists(exp): shutil.rmtree(exp)
    shutil.copytree(os.path.join(disc, "PS3_GAME"), exp)
    updates = [
        ("01.01", "03.5500", [
            ("USRDIR", None),
            ("USRDIR/EBOOT.BIN", npdrm_eboot(b"v101")),
            ("USRDIR/data/level00.dat", b"level 0 - patched in 1.01\n" * 100),
            ("USRDIR/patch", None),
            ("USRDIR/patch/patch1.dat", b"patch file from 1.01\n" * 50),
        ]),
        ("01.02", "04.2100", [
            ("USRDIR/data/level01.dat", b"level 1 - patched in 1.02\n" * 100),
            ("USRDIR/patch/patch1.dat", b"patch file replaced in 1.02\n" * 70),
            ("USRDIR/dlc/extra/bonus.bin", os.urandom(300_001)),   # nested dir with no dir entries
        ]),
    ]
    xml = [f'<?xml version="1.0" encoding="UTF-8"?>\n<titlepatch status="alive" titleid="{TID}">\n  <tag name="{TID}_T1" popup="true" signoff="true">']
    for n, (ver, sysver, files) in enumerate(updates):
        cid = f"EP0001-{TID}_00-HOMEBREWRACERDEM"
        items = [("PARAM.SFO", sfo([("APP_VER", ver), ("CATEGORY", "GD"), ("PS3_SYSTEM_VER", sysver), ("TITLE_ID", TID), ("TITLE", "Homebrew Racer Demo")]))] + files
        data = retail_pkg(cid, items)
        name = f"{cid}-A{ver.replace('.', '')}-V0100-PE.pkg"
        open(os.path.join(out, "pkg", name), "wb").write(data)
        sha = hashlib.sha1(data if n == 0 else data[:-0x20]).hexdigest()   # both variants appear in the wild
        xml.append(f'    <package version="{ver}" size="{len(data)}" sha1sum="{sha}" url="{base}/pkg/{name}" ps3_system_ver="{sysver}"/>')
        for path, d in files:
            p = os.path.join(exp, path)
            if d is None: os.makedirs(p, exist_ok=True)
            else:
                os.makedirs(os.path.dirname(p), exist_ok=True); open(p, "wb").write(d)
    xml.append("  </tag>\n</titlepatch>\n")
    open(os.path.join(out, TID, f"{TID}-ver.xml"), "w").write("\n".join(xml))
    print("fake update server ready:", out)

if __name__ == "__main__":
    main()
