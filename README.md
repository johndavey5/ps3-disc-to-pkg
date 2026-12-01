<p align="center">
  <img src="src/PS3DiscToPkg/Assets/app.png" width="96" alt="PS3 Disc to PKG logo" />
</p>

<h1 align="center">PS3 Disc to PKG</h1>

<p align="center">
  <b>Turn a PS3 Blu-ray game into an installable <code>.pkg</code> file in one click.</b><br/>
  A modern, dark-themed Windows app. No command line needed.
</p>

<p align="center">
  <a href="https://github.com/johndavey5/ps3-disc-to-pkg/releases/latest"><b>⬇ Download PS3DiscToPkg.exe</b></a>
  ·
  <a href="#how-it-works">How it works</a>
  ·
  <a href="#installing-the-pkg-on-your-ps3">Installing on PS3</a>
  ·
  <a href="#troubleshooting">Troubleshooting</a>
</p>

![PS3 Disc to PKG converting a game](docs/images/04-converting.png)

---

## Features

- **One-click conversion.** Insert a disc (or choose a folder or ISO), press **Convert to PKG**, and you get a `.pkg` file.
- **Automatic disc detection.** The app scans your optical drives for a PS3 disc (`PS3_DISC.SFB` / `PS3_GAME`) when it starts.
- **Reads straight from your Blu-ray drive.** Encrypted PS3 discs are read sector by sector and decrypted on the fly with the disc's key (`.ird` or `.dkey` file). You only need to load the key once; after that, the same disc converts in one click.
- **Four kinds of input:**
  - a Blu-ray drive letter, for example `E:\` (encrypted PS3 disc plus its key, or already-decrypted data)
  - a game folder ("JB folder" format, with `PS3_GAME` inside it)
  - a decrypted `.iso` image (ISO 9660 and Joliet, with support for files over 4 GB)
  - an **encrypted** `.iso` image (for example a redump dump) plus its key
- **Optional game updates.** Click **Check for updates** and the app asks Sony's PS3 update server for the game's official patches. Tick **Update to vX.XX before converting** and the updates are downloaded, SHA-1 checked and merged into the package, so you install the latest version in one go.
- **Fits on a FAT32 USB drive.** Packages over 4 GB are split into parts under 4 GB (`Game.pkg.66600`, `Game.pkg.66601`, …), the naming multiMAN uses. A step-by-step `HOW TO INSTALL.txt` and a `join parts.bat` (to rebuild the single `.pkg` on your PC) are written next to them.
- **Automatic cover art.** The game's box art is downloaded from GameTDB, shown in the app, and saved next to the PKG as a `.jpg`. Only the title ID is sent, and downloaded art is cached.
- **Game preview.** Shows the game's icon (`ICON0.PNG`), background art (`PIC1.PNG`), title, title ID, region, version, size and file count.
- **Fast.** Files are streamed, so even 25–50 GB games never need to fit in RAM. Encryption runs on all CPU cores (about 95 MB/s on 4 cores), which is faster than a Blu-ray drive can read.
- **Safe output.** The app checks free disk space before it starts. It writes to a `.part` file and renames it only when the package is complete, so you never end up with a half-finished `.pkg`.
- **Live progress.** A progress bar shows speed, time remaining, the current file and an activity log. You can cancel at any time.
- **Advanced options.** You can set your own content ID, turn the DG → HG category patch on or off, and run an optional external EBOOT re-sign tool.
- **Command-line version** (`ps3disc2pkg-cli.exe`) for scripting and batch jobs.
- **Self-contained.** One `.exe` file. You don't need to install .NET.

## Screenshots

These are real screenshots of the app. It was running the bundled sample test disc (`tools/make_sample_disc.py`), which is a homebrew placeholder, not a commercial game.

| | |
|---|---|
| **1. Start-up**: no disc inserted yet<br/>![start](docs/images/01-start.png) | **2. Game loaded**: icon, art and details read from `PARAM.SFO`<br/>![loaded](docs/images/02-game-loaded.png) |
| **3. Advanced options**: content ID, category patch, EBOOT hook<br/>![advanced](docs/images/03-advanced-options.png) | **4. Converting**: live speed, time remaining and log<br/>![converting](docs/images/04-converting.png) |
| **5. Done**: this 4.5 GB game was split into two FAT32-sized parts, with cover art and install notes; click **Show PKG** to open the folder<br/>![done](docs/images/05-done.png) | **6. Encrypted disc**: the app asks for the disc key once<br/>![key](docs/images/06-encrypted-disc-needs-key.png) |
| **7. Decrypting**: with the key loaded, the disc is decrypted while converting<br/>![decrypted](docs/images/07-decrypted-with-key.png) | **8. Updates**: **Check for updates** found v01.02, and it will be merged in before converting<br/>![updates](docs/images/08-update-available.png) |

## Download and quick start

1. Download **`PS3DiscToPkg.exe`** from the [Releases page](https://github.com/johndavey5/ps3-disc-to-pkg/releases/latest).
2. Run it. You don't need to install anything. Windows SmartScreen may warn you because the exe is not code-signed. Click *More info → Run anyway*.
3. Insert your PS3 disc, or click **Folder** or **ISO** to choose a dump.
4. *(Optional)* Click **Check for updates**. If a newer version exists, leave **Update to vX.XX before converting** ticked.
5. If the app says the disc is encrypted, click **Load key file** and pick the game's `.ird` or `.dkey` file. This is only needed once per game (see [Reading discs](#reading-discs-from-a-blu-ray-drive)).
6. Click **⚡ Convert to PKG**.
7. Copy the `.pkg` file to your PS3 and install it (see [Installing the PKG on your PS3](#installing-the-pkg-on-your-ps3)).

By default, packages are saved to `Documents\PS3 PKG\<Game Title> [<TITLE ID>].pkg`.

### Requirements

| | |
|---|---|
| PC | Windows 10 or 11, 64-bit |
| Disk space | About the size of the game (the PKG is the game size plus a few KB) |
| PS3 | A console running **Custom Firmware (CFW)** or **PS3HEN**, with *Package Manager → Install Package Files* available |
| Drive | A **Blu-ray** drive that can read PS3 discs (see below). DVD-only drives cannot read Blu-ray discs. |
| Source | A PS3 disc plus its key, an encrypted ISO plus its key, or a decrypted JB folder / ISO |

## Reading discs from a Blu-ray drive

PS3 game discs are **encrypted**. A PC Blu-ray drive can see the file names on a PS3 disc, but the game data itself is scrambled. Every PS3 disc has its own 16-byte **disc key**. PS3 Disc to PKG uses that key to decrypt the disc while it converts:

1. Insert the disc. The app finds it automatically, reads `PS3_DISC.SFB` (always unencrypted) to get the title ID, and sees that the data is encrypted.
2. It looks for a key file named after the title ID (for example `BLUS30443.ird` or `BLUS30443.dkey`) in:
   - the `keys` folder next to `PS3DiscToPkg.exe`
   - `Documents\PS3 PKG\keys`

   If the title ID can't be read, it tries every key in those folders and keeps the one that actually decrypts the disc.
3. If no key is found, the app shows **Load key file (.ird / .dkey)** and a box where you can paste the 32-character key. A key you load is copied to `Documents\PS3 PKG\keys`, so next time the disc converts in one click.
4. The app checks the key. If `PARAM.SFO` and `EBOOT.BIN` are still unreadable after decryption, it tells you the key is wrong instead of writing a broken package.

**Where keys come from.** The app **does not ship or download any keys**. Use the key for a disc you own:

- **`.ird` files** ("ISO Rebuild Data") are created by PS3 dumping tools such as ManaGunZ and ps3-disc-dumper and are shared by the PS3 preservation community.
- **`.dkey` files** contain just the disc key as 32 hex characters. redump.org lists the key for each verified disc.
- With CFW or HEN, ManaGunZ can read the key from your own disc on your console.

**Which drives work.** Raw sector access is done through Windows (`\\.\E:`). The drive must be able to read PS3 Blu-ray discs at all. Many LG, ASUS and Pioneer BD drives can, but some drives refuse PS3 discs entirely, and DVD drives cannot read Blu-ray discs. Read errors are retried up to five times. If a disc keeps failing, clean it and try again.

**Already decrypted?** JB folders and decrypted ISOs made on a PS3 (with webMAN MOD, multiMAN or ManaGunZ) are used directly, with no key needed.

> ⚖️ Only use this tool with games you own. It is intended for making personal backups and for homebrew development.

## How it works

The conversion runs in six steps (`src/PS3DiscToPkg.Core/DiscConverter.cs`).

### 1. Opening the source

Drives and folders are read directly from the file system (`FolderSource`). Disc paths are case-insensitive.
ISO files are read with a small built-in **ISO 9660 reader** (`IsoSource`). It prefers the Joliet tree (long file names) and joins *multi-extent* records, which is how ISO 9660 stores files larger than 4 GB. All sources share one interface (`IGameSource`), so every later step is the same whatever the input.

### 1b. Decrypting encrypted discs

Sector 0 of every PS3 disc holds a **region map**: a big-endian count of *plain* regions, followed by `(first sector, last sector)` pairs from offset `0x08`. Everything between two plain regions is encrypted:

```
sector 0:  [count=N][pad][start0,end0][start1,end1]...        plain regions
           encrypted = (end0+1 .. start1-1), (end1+1 .. start2-1), ...
per encrypted sector s:  AES-128-CBC-decrypt(key = disc key, IV = 00…00 ‖ uint32_be(s))
```

`DecryptingSectorReader` decrypts those sectors as they are read. The ISO 9660 reader sits on top of it, so the rest of the pipeline is identical for plain and encrypted discs. The key comes from:

- a `.dkey` file, which holds the key directly, or
- an `.ird` file, which holds `data1`. The key is `AES-128-CBC-encrypt(data1)` with the public "D1" constants, the same derivation PS3 dumping tools use.

### 2. Inspecting the game

`PS3_GAME/PARAM.SFO` is parsed (`SfoFile`). This is a small little-endian key/value database:

```
0x00  "\0PSF" magic, version, key-table offset, data-table offset, entry count
0x14  index entries: key offset, format (utf8 / utf8-special / int32), length, max length, data offset
      key table (ASCII, NUL terminated)  →  data table (values, padded to max length)
```

From it the app reads `TITLE`, `TITLE_ID`, `CATEGORY`, `VERSION` and `APP_VER`. It also loads `ICON0.PNG` and `PIC1.PNG` for the preview and checks the SELF magic of `EBOOT.BIN`, which is how it detects encrypted data.

### 3. Building the content ID and choosing the install folder

Every PKG needs a 36-character content ID:

```
EP0001-HDES99999_00-HOMEBREWRACERDEM
│      │            └─ 16-character label (A-Z, 0-9), taken from the game title
│      └─ title ID: decides the install folder /dev_hdd0/game/HDES99999/
└─ region prefix (UP = US, EP = EU, JP = Japan, HP = Asia), taken from the 3rd letter of the disc's title ID
```

**Why the game gets its own folder.** A disc game keeps its *game data* and *updates* in `/dev_hdd0/game/<disc ID>/` (for example `BLUS31156` for GTA V), with category `GD`. If the converted game (category `HG`) is installed into that same folder, the game finds an HDD game where it expects its game data, and says **"The game data is corrupted. The game will close. You must delete the game data to play this game."** So the app installs the converted game into a folder of its own: the disc ID with `HD` as the first two letters (`BLUS31156` → `HDUS31156`, `BLES01807` → `HDES01807`, `BLJM61019` → `HDJM61019`). No official PS3 title ID starts with `HD`. The packaged `PARAM.SFO` gets the same `TITLE_ID`, and the game's own game data folder is left alone. This applies to every game. You can turn it off under *Advanced options* (*Install to its own folder*), but that isn't recommended.

You can change it under *Advanced options*.

### 4. Patching PARAM.SFO

Disc games have `CATEGORY = DG` ("disc game"), and the XMB only boots those from a disc. The app rewrites it to **`HG` ("HDD game")** inside the package, so the installed game gets its own bootable icon on the XMB. The original disc and files are never modified. The patched SFO only exists in memory.

### 5. Optional: re-signing EBOOT.BIN

A disc `EBOOT.BIN` is signed for disc boot. Many CFW/HEN setups run it from the HDD as is, but some games need the EBOOT converted to an NPDRM (free license) EBOOT first. The app **does not include any Sony keys**. If you have your own re-signing tool, enter its command line under *Advanced options*, for example:

```
"C:\tools\resign.bat" {in} {out}
```

`{in}` is replaced with the original EBOOT, `{out}` with the file the tool must write, and `{contentid}` with the content ID. If the result is an NPDRM SELF, it is flagged as one in the package.

### 5b. Cover art

When a game loads, `CoverArt` requests `https://art.gametdb.com/ps3/<coverHQ|coverM|cover>/<region>/<TITLE ID>.jpg`. It tries the region folders that match the title ID first (for example `EN`, `FR`, `DE`… for `BLES`, or `US` for `BLUS`). The image is cached in `%LOCALAPPDATA%\PS3DiscToPkg\covers`, shown next to the game details, and saved as `<package name>.jpg` after conversion. If the site can't be reached or has no art, the app logs it and carries on; cover art never blocks a conversion. Both options can be turned off under *Advanced options*.

### 5c. Updating the game (optional)

**Check for updates** downloads the same update list the PS3 uses:

```
https://a0.ww.np.dl.playstation.net/tpl/np/<TITLE ID>/<TITLE ID>-ver.xml
<titlepatch titleid="BLUS30443">
  <tag ...>
    <package version="01.01" size="…" sha1sum="…" url="http://b0.ww.np.dl.playstation.net/…-A0101-V0100-PE.pkg" ps3_system_ver="03.5500"/>
    <package version="01.02" … />
```

If you leave **Update to vX.XX before converting** ticked, the conversion first downloads every update package in order. Each one is checked against the size and SHA-1 in that list, and verified downloads are cached in `%LOCALAPPDATA%\PS3DiscToPkg\updates` for next time. Then:

1. Each official update is a **retail PKG**. `RetailPkg` reads it in place, decrypting its AES-128-CTR data area (public PS3 package key, counter = the package's IV + block number). Nothing is unpacked to disk.
2. The updates' files are laid over the disc's files, oldest first. Changed files are replaced, new files and folders are added, and a patched `EBOOT.BIN` is flagged as an NPDRM SELF if it is one.
3. The update's own `PARAM.SFO` (category GD) is **not** copied. Instead, the disc's `PARAM.SFO` gets the update's `APP_VER`, and `PS3_SYSTEM_VER` is raised if the update needs newer firmware. It keeps `CATEGORY = HG`, so the game still boots from the XMB.

The finished package installs the game already updated to the latest version. If an update needs newer firmware (for example 4.81), the log says so.

> **About Sony's certificates.** Sony's PS3 servers use certificates issued by Sony's private *SCEI DNAS Root* CA, which Windows doesn't trust, and whose names don't always match the server (for example `*.np.dl.playstation.net` for `a0.ww.np.dl.playstation.net`). Like the RPCS3 tools, the app accepts a certificate **only if it was issued by "SCEI DNAS Root" and the server is a `playstation.net` host**. Every other certificate is checked normally. Older TLS versions are allowed where Windows permits them, and if HTTPS still fails the list is requested over plain HTTP. Update packages are only downloaded from `playstation.net` hosts and must match the SHA-1 in the list. Only the title ID is sent.

### 6. Writing the PKG

`PkgBuilder` writes a PS3 **debug (fake-signed) package**. This is the format CFW and PS3HEN install through *Install Package Files*. The layout follows the open-source PSL1GHT `pkg.py` reference. All values are big-endian:

```
offset  size   content
0x000   0x80   header:  magic 7F 50 4B 47 ("\x7FPKG"), type 1 (debug, PS3), metadata offset/count,
               item count, total size, data offset (0x140), data size, content ID,
               QA digest (16 bytes, used as the encryption key), encrypted K-licensee
0x080   0x40   header digest  = SHA1(header)[3..19] + encrypted padding
0x0C0   0x40   metadata: DRM type 3 (free), content type 5 (game exec), package flags 0x0E, data size, packager version
0x100   0x40   metadata digest
0x140   ...    ENCRYPTED DATA AREA
               ├─ item table: n × 32 bytes (name offset/length, data offset/size, flags: file/dir/NPDRM SELF)
               ├─ file names (each padded to 16 bytes)
               └─ file contents (each padded to 16 bytes)
end     0x60   trailer
```

**Debug encryption:** for each 16-byte block *i* of the data area, the key stream is

```
SHA1( QA[0..8] ‖ QA[0..8] ‖ QA[8..16] ‖ QA[8..16] ‖ 24 zero bytes ‖ uint64_be(i) )[0..16]
```

and the data is XOR-ed with it. Every block is independent, so the app splits each 8 MB chunk across all CPU cores. It also uses a SHA-1 implementation specialised for this fixed 64-byte input (`DebugKeystream.cs`), which makes it about 3.5× faster than calling the system SHA-1 APIs for each block. Data is streamed from the disc → encrypted → written, so memory use stays at a few tens of MB whatever the game size.

When the PS3 installs the package, it decrypts the data area with the same formula and writes the files to `/dev_hdd0/game/<TITLE ID>/`.

### Verified output

- Unit tests (`tests/`) cover region maps, sector decryption against real AES, IRD parsing (versions 6–9) and key derivation, cover-art URL order, update lists, retail PKG decryption and merging updates over disc files, PARAM.SFO round-trips, encrypted-data detection, NPDRM detection, content IDs, a check of the key stream against the reference SHA-1, and a full convert → decrypt → compare of every file. An encrypted test ISO (made with `tools/make_encrypted_test_iso.py`) converts to a package that is byte-for-byte identical to the one made from the unencrypted image, whether the key comes from an `.ird`, a `.dkey` or the keys folder.
- `tools/verify_pkg.py` is a **separate pure-Python checker**. It checks every digest, the K-licensee and the item table, and can compare each file in the package with the original folder:

```bash
python tools/verify_pkg.py "Homebrew Racer Demo [BLES99999].pkg" --compare "path/to/PS3_GAME"
```

## Installing the PKG on your PS3

**Packages up to 4 GB** are written as one `.pkg` file:

1. Copy it to the **root of a FAT32 USB drive** and plug the drive into the PS3's right-most USB port.
2. Go to *Game → Package Manager → Install Package Files → Standard* (on HEN: *Package Manager → Install Package Files*) and choose the package.

**Packages over 4 GB** can't be stored as a single file on FAT32, so the app splits them (the *Split packages over 4 GB for FAT32 USB* option is on by default):

```
Homebrew Racer Demo [BLES99999].pkg.66600        4,294,901,760 bytes  (4 GiB - 64 KiB)
Homebrew Racer Demo [BLES99999].pkg.66601        the rest
Homebrew Racer Demo [BLES99999] - HOW TO INSTALL.txt
Homebrew Racer Demo [BLES99999] - join parts.bat
```

Keep the parts together and don't rename them. Then pick one of these:

| Method | Steps |
|---|---|
| **multiMAN** (FAT32 USB) | Copy all the parts to the root of the FAT32 USB drive. Open multiMAN on the PS3 and install the package from its package list. multiMAN reads `.66600`, `.66601`, … parts and joins them for you. |
| **Join on your PC + FTP** | Double-click `join parts.bat`. It runs Windows' `copy /b` to rebuild the single `.pkg`. Upload it by FTP (webMAN MOD or multiMAN FTP server) to `/dev_hdd0/packages/` and install it from *Install Package Files → Standard*. |
| **Join on your PC + exFAT/NTFS USB** | Join the parts as above, copy the `.pkg` to a `/PKG` folder on an exFAT or NTFS USB drive, then install it with webMAN MOD + prepISO. |

> The PS3's own *Install Package Files* menu does not read split parts directly, and webMAN MOD can't install them either. Use multiMAN, or join them first. Turn splitting off under *Advanced options* if you always copy by FTP.

After installation, the game appears under *Game* on the XMB with its own icon. The installer needs free HDD space of about twice the package size while it installs. You can delete the package afterwards.

### How splitting works

The package is written through `SplitFileStream`, which starts a new part file whenever the current one reaches 4 GiB − 64 KiB. That's below FAT32's limit of 4 GiB − 1 byte, and aligned for fast copies. Parts are written as `*.tmp` files and renamed only when the package is complete, so a cancelled or failed conversion leaves nothing behind. Joining the parts byte for byte (`copy /b` or `cat`) gives exactly the same file as an unsplit build. The test-suite checks this, and a 4.5 GB package was checked the same way. A package that fits in one part is always written as a normal `.pkg`.

## Advanced options

| Option | Default | Description |
|---|---|---|
| Content ID | auto | 36-character ID. Characters 8–16 (the title ID) set the install folder. |
| Make bootable from XMB | on | Patches `CATEGORY` from `DG` to `HG` in the packaged `PARAM.SFO`. |
| Update to vX.XX before converting | off (on after an update is found) | Shown after **Check for updates**. Merges the official updates into the package. |
| Install to its own folder `HDxxxxxxx` | on | Installs to `/dev_hdd0/game/HD…` instead of the disc's title-ID folder, which holds the game's game data and updates. Turning it off makes many games report *"The game data is corrupted"*. |
| Split packages over 4 GB for FAT32 USB | on | Writes `.pkg.66600`, `.66601`, … parts under 4 GB, plus install notes and a join script. Smaller packages stay one file. |
| Download cover art automatically | on | Fetches box art from GameTDB (only the title ID is sent). |
| Save cover art next to the PKG | on | Writes `<package name>.jpg` beside the `.pkg`. |
| EBOOT re-sign command | empty | External tool to run on `EBOOT.BIN` before packaging (see step 5). |
| Output folder | `Documents\PS3 PKG` | Where the `.pkg` file is written. |

## Command line

`ps3disc2pkg-cli.exe` is included in each release:

```bash
ps3disc2pkg-cli.exe --scan
```

```bash
ps3disc2pkg-cli.exe E:\ "D:\PKG\My Game.pkg"
```

```bash
ps3disc2pkg-cli.exe E:\ --key "D:\Keys\BLUS30443.ird" --cover
```

```bash
ps3disc2pkg-cli.exe "D:\Dumps\BLUS12345.iso" --key 0123456789ABCDEF0123456789ABCDEF
```

```bash
ps3disc2pkg-cli.exe "D:\Dumps\BLUS12345" --content-id UP0001-BLUS12345_00-MYGAME0000000000
```

```bash
ps3disc2pkg-cli.exe E:\ "D:\PKG\Big Game.pkg" --no-split
```

```bash
ps3disc2pkg-cli.exe E:\ --update
```

```bash
ps3disc2pkg-cli.exe --check-updates BLUS31156
```

`--check-updates` only shows what Sony's update server lists for a title ID (version, size, firmware and URL of each update) and downloads nothing. It's handy for checking a game, or for troubleshooting the update check.

Large packages are split for FAT32 by default. Use `--no-split` for one file, or `--part-size <MiB>` for a different part size.

```bash
ps3disc2pkg-cli.exe "D:\GAMES\My Game" --keep-category --resign "C:\tools\resign.bat {in} {out}"
```

The GUI also accepts a path as its first argument: `PS3DiscToPkg.exe "D:\GAMES\My Game"`.

## Troubleshooting

| Message / problem | Cause and fix |
|---|---|
| *"This disc is encrypted. Load its disc key…"* | Click **Load key file** and choose the game's `.ird` / `.dkey`, or put it in the `keys` folder and press ↻ (see [Reading discs](#reading-discs-from-a-blu-ray-drive)). |
| *"The disc key is wrong"* | The key is for a different disc or region. Check that the title ID (for example BLUS30443) matches. |
| *"The key file is for BLES…, but this disc is BLUS…"* | Each region's disc has its own key. Get the key for your exact title ID. |
| *"Windows refused raw access to E:"* | Close other programs that use the drive (players, burning tools), then try again. Running as administrator can help. |
| *"Could not read sector … after 5 attempts"* | The disc is dirty or scratched, or the drive can't read PS3 discs. Clean the disc, or try another BD drive. |
| *"Encrypted data can only be decrypted from a Blu-ray drive or an .iso image"* | A copied folder of an encrypted disc can't be decrypted (the sector layout is lost). Convert from the disc or an ISO instead. |
| *"The game data is corrupted. The game will close. You must delete the game data to play this game."* | The game was installed into the disc's game-data folder. Packages from v1.3.3 or earlier did this. To fix it: (1) on the PS3, go to *Game → Game Data Utility*, and delete the game's entry (for example *Grand Theft Auto V*). This removes the old install and its game data. Your saves are separate and are **not** deleted. (2) Convert again with v1.3.4 or newer, which installs to `HDxxxxxxx`, and install the new PKG. (3) Updates installed from the PS3's own update menu go to the disc's folder and don't apply to the converted game, so use **Check for updates** → *Update to vX.XX before converting* instead. |
| *"Up to date"* although the game has updates | The Activity log shows what the server answered (*"Update server for BLUS31156: HTTPS 200, … update(s) listed"*). Run `ps3disc2pkg-cli.exe --check-updates <TITLE ID>` and compare. Check that the title ID shown in the app matches your disc's region (for example BLUS31156 for GTA V US, BLES01807 for EU). |
| *"Update check failed – see Activity"* | The Activity log shows the exact reason after *"Could not connect to the PlayStation update server:"*. Check your internet connection, firewall and antivirus (some HTTPS-scanning antivirus tools block Sony's servers), then click **Check for updates** again. The conversion still works without the update. |
| *"Update … failed its SHA-1 check"* | The download was damaged. Convert again and it will be downloaded again. |
| Updated game asks for a newer firmware | The update needs the firmware shown in the log (`PS3_SYSTEM_VER`). Update your CFW/HEN, or untick the update box to convert the disc version. |
| No cover art | The game isn't on GameTDB yet, or the PC is offline. The conversion still works. |
| *"This is not a PS3 game disc: PS3_GAME/PARAM.SFO was not found"* | Choose the folder that **contains** `PS3_GAME` (or the `PS3_GAME` folder itself). |
| *"Not enough free space"* | The output drive needs about the size of the game. Choose another output folder. |
| No disc detected | Click ↻ to rescan, or use **Folder** / **ISO**. |
| Game installs but shows a black screen or error 8001003x | The disc EBOOT needs re-signing for HDD boot on your firmware. Use the EBOOT re-sign hook, or keep the game in folder/ISO format and use webMAN MOD instead. |
| PS3 says the package is corrupted | Re-copy the file. If you joined split parts, make sure every `.666xx` part was present and none was renamed. |
| Package Manager doesn't list my split package | The XMB installer can't read `.66600` parts. Use multiMAN, or run `join parts.bat` and install the joined `.pkg` (see [Installing the PKG](#installing-the-pkg-on-your-ps3)). |
| SmartScreen warning | The exe is not code-signed. Click *More info → Run anyway*, or build it yourself from source. |

## Building from source

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```bash
git clone https://github.com/johndavey5/ps3-disc-to-pkg.git
```

```bash
cd ps3-disc-to-pkg
```

```bash
dotnet test
```

```bash
dotnet publish src/PS3DiscToPkg -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish
```

Pushing a tag such as `v1.0.1` makes the GitHub Actions workflow (`.github/workflows/release.yml`) build both exes on Windows and attach them to a release.

### Project layout

```
src/PS3DiscToPkg.Core/     conversion engine (no UI)
  Sources/                 FolderSource, IsoSource (ISO 9660 + Joliet + multi-extent),
                           SectorReader (ISO file / raw drive / on-the-fly decryption)
  DiscOpener.cs            plain-or-encrypted detection, automatic key lookup
  DiscKeys.cs              .ird / .dkey / hex key loading
  CoverArt.cs              GameTDB cover art download + cache
  GameUpdates.cs           update list (-ver.xml), downloads, SHA-1 checks
  RetailPkg.cs             reads official (retail) PKGs such as game updates
  SfoFile.cs               PARAM.SFO reader/writer
  PkgBuilder.cs            debug PKG writer (streaming, multi-threaded)
  SplitFileStream.cs       FAT32 part splitting (.pkg.66600, .66601, ...) + join script
  DebugKeystream.cs        fast SHA-1 key stream
  DiscConverter.cs         inspect → patch → package pipeline
  DiscScanner.cs           finds PS3 discs in optical drives
src/PS3DiscToPkg/          Avalonia GUI (MVVM)
src/PS3DiscToPkg.Cli/      command-line front end
tests/                     xUnit tests
tools/make_sample_disc.py  creates a fake test disc (used for the screenshots)
tools/verify_pkg.py        independent PKG checker
tools/make_encrypted_test_iso.py  turns a test ISO into an encrypted PS3-style ISO + .dkey/.ird
tools/make_test_updates.py        fake update server (retail update PKGs + -ver.xml) for testing
```

## Credits

- PKG format: the PSL1GHT `tools/ps3py/pkg.py` reference implementation and the PS3 Developer Wiki.
- Disc encryption layout and IRD format: the PS3 preservation community (PS3Dec, ps3-disc-dumper, redump.org).
- Cover art: [GameTDB](https://www.gametdb.com/PS3).
- UI: [Avalonia UI](https://avaloniaui.net/) with the Inter font and the CommunityToolkit.Mvvm library.

## License

[MIT](LICENSE). PlayStation and PS3 are trademarks of Sony Interactive Entertainment. This project is not affiliated with or endorsed by Sony.
