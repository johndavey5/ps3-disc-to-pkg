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
- **Three kinds of input:**
  - a Blu-ray drive letter, for example `E:\` (needs decrypted data, see [Reading discs](#reading-discs-important))
  - a game folder ("JB folder" format, with `PS3_GAME` inside it)
  - a **decrypted** `.iso` image (ISO 9660 and Joliet, with support for files over 4 GB)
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
| **5. Done**: click **Show PKG** to open the output folder<br/>![done](docs/images/05-done.png) | |

## Download and quick start

1. Download **`PS3DiscToPkg.exe`** from the [Releases page](https://github.com/johndavey5/ps3-disc-to-pkg/releases/latest).
2. Run it. You don't need to install anything. Windows SmartScreen may warn you because the exe is not code-signed. Click *More info → Run anyway*.
3. Insert your PS3 disc, or click **Folder** or **ISO** to choose a dump.
4. Click **⚡ Convert to PKG**.
5. Copy the `.pkg` file to your PS3 and install it (see [Installing the PKG on your PS3](#installing-the-pkg-on-your-ps3)).

By default, packages are saved to `Documents\PS3 PKG\<Game Title> [<TITLE ID>].pkg`.

### Requirements

| | |
|---|---|
| PC | Windows 10 or 11, 64-bit |
| Disk space | About the size of the game (the PKG is the game size plus a few KB) |
| PS3 | A console running **Custom Firmware (CFW)** or **PS3HEN**, with *Package Manager → Install Package Files* available |
| Source | A **decrypted** copy of the disc: a drive with readable data, a JB folder or a decrypted ISO |

## Reading discs (important)

PS3 game discs are **encrypted**. A normal PC Blu-ray drive can see the file names on the disc, but the game files themselves are unreadable without the disc's decryption key. That key is normally only available to a PS3.

PS3 Disc to PKG **does not break disc encryption**. It checks whether the data it reads is valid:

- `PS3_GAME/PARAM.SFO` must be a valid SFO file.
- `PS3_GAME/USRDIR/EBOOT.BIN` must start with the `SCE\0` SELF header.

If either check fails, the app tells you that the data is still encrypted and does not produce a broken package.

Ways to get a decrypted copy of **a disc you own**:

1. **On your PS3 (easiest):** with CFW or HEN, use **webMAN MOD**, **multiMAN** or **ManaGunZ** to copy the disc to the internal HDD or a USB drive as a folder (`GAMES/<name>/PS3_GAME/...`) or as a decrypted ISO. Copy it to your PC and open it with **Folder** or **ISO**.
2. **On your PC:** some Blu-ray drives with compatible firmware can be used with a PS3 disc dumping tool that writes decrypted files. Point PS3 Disc to PKG at the folder that tool creates.

> ⚖️ Only use this tool with games you own. It is intended for making personal backups and for homebrew development.

## How it works

The conversion runs in six steps (`src/PS3DiscToPkg.Core/DiscConverter.cs`).

### 1. Opening the source

Drives and folders are read directly from the file system (`FolderSource`). Disc paths are case-insensitive.
ISO files are read with a small built-in **ISO 9660 reader** (`IsoSource`). It prefers the Joliet tree (long file names) and joins *multi-extent* records, which is how ISO 9660 stores files larger than 4 GB. All sources share one interface (`IGameSource`), so every later step is the same whatever the input.

### 2. Inspecting the game

`PS3_GAME/PARAM.SFO` is parsed (`SfoFile`). This is a small little-endian key/value database:

```
0x00  "\0PSF" magic, version, key-table offset, data-table offset, entry count
0x14  index entries: key offset, format (utf8 / utf8-special / int32), length, max length, data offset
      key table (ASCII, NUL terminated)  →  data table (values, padded to max length)
```

From it the app reads `TITLE`, `TITLE_ID`, `CATEGORY`, `VERSION` and `APP_VER`. It also loads `ICON0.PNG` and `PIC1.PNG` for the preview and checks the SELF magic of `EBOOT.BIN`, which is how it detects encrypted data.

### 3. Building the content ID

Every PKG needs a 36-character content ID:

```
EP0001-BLES99999_00-HOMEBREWRACERDEM
│      │            └─ 16-character label (A-Z, 0-9), taken from the game title
│      └─ title ID: decides the install folder /dev_hdd0/game/BLES99999/
└─ region prefix (UP = US, EP = EU, JP = Japan, HP = Asia), taken from the 3rd letter of the title ID
```

You can change it under *Advanced options*.

### 4. Patching PARAM.SFO

Disc games have `CATEGORY = DG` ("disc game"), and the XMB only boots those from a disc. The app rewrites it to **`HG` ("HDD game")** inside the package, so the installed game gets its own bootable icon on the XMB. The original disc and files are never modified. The patched SFO only exists in memory.

### 5. Optional: re-signing EBOOT.BIN

A disc `EBOOT.BIN` is signed for disc boot. Many CFW/HEN setups run it from the HDD as is, but some games need the EBOOT converted to an NPDRM (free license) EBOOT first. The app **does not include any Sony keys**. If you have your own re-signing tool, enter its command line under *Advanced options*, for example:

```
"C:\tools\resign.bat" {in} {out}
```

`{in}` is replaced with the original EBOOT, `{out}` with the file the tool must write, and `{contentid}` with the content ID. If the result is an NPDRM SELF, it is flagged as one in the package.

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

- Unit tests (`tests/`) cover PARAM.SFO round-trips, encrypted-data detection, NPDRM detection, content IDs, a check of the key stream against the reference SHA-1, and a full convert → decrypt → compare of every file.
- `tools/verify_pkg.py` is a **separate pure-Python checker**. It checks every digest, the K-licensee and the item table, and can compare each file in the package with the original folder:

```bash
python tools/verify_pkg.py "Homebrew Racer Demo [BLES99999].pkg" --compare "path/to/PS3_GAME"
```

## Installing the PKG on your PS3

1. **PKG smaller than 4 GB:** copy it to the **root of a FAT32 USB drive**, plug it into the PS3's right-most USB port, then go to *Game → Package Manager → Install Package Files → Standard* (on HEN: *Package Manager → Install Package Files*) and choose the package.
2. **PKG larger than 4 GB:** FAT32 cannot store files over 4 GB. Upload the PKG over FTP (webMAN MOD or multiMAN FTP server) to **`/dev_hdd0/packages/`**, then install it from *Install Package Files → Standard* in the same way.
3. After installation, the game appears under *Game* on the XMB with its own icon. The installer needs free HDD space of about twice the PKG size during installation. You can delete the PKG afterwards.

## Advanced options

| Option | Default | Description |
|---|---|---|
| Content ID | auto | 36-character ID. Characters 8–16 (the title ID) set the install folder. |
| Make bootable from XMB | on | Patches `CATEGORY` from `DG` to `HG` in the packaged `PARAM.SFO`. |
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
ps3disc2pkg-cli.exe "D:\Dumps\BLUS12345.iso" --content-id UP0001-BLUS12345_00-MYGAME0000000000
```

```bash
ps3disc2pkg-cli.exe "D:\GAMES\My Game" --keep-category --resign "C:\tools\resign.bat {in} {out}"
```

The GUI also accepts a path as its first argument: `PS3DiscToPkg.exe "D:\GAMES\My Game"`.

## Troubleshooting

| Message / problem | Cause and fix |
|---|---|
| *"EBOOT.BIN is not a valid SELF file – the disc data is still encrypted"* | You picked a PS3 disc in a normal PC drive. Make a decrypted dump first (see [Reading discs](#reading-discs-important)). |
| *"This is not a PS3 game disc: PS3_GAME/PARAM.SFO was not found"* | Choose the folder that **contains** `PS3_GAME` (or the `PS3_GAME` folder itself). |
| *"Not enough free space"* | The output drive needs about the size of the game. Choose another output folder. |
| No disc detected | Click ↻ to rescan, or use **Folder** / **ISO**. |
| Game installs but shows a black screen or error 8001003x | The disc EBOOT needs re-signing for HDD boot on your firmware. Use the EBOOT re-sign hook, or keep the game in folder/ISO format and use webMAN MOD instead. |
| PS3 says the package is corrupted | Re-copy the file. FAT32 drives silently truncate files over 4 GB, so use FTP for those (see above). |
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
  Sources/                 FolderSource, IsoSource (ISO 9660 + Joliet + multi-extent)
  SfoFile.cs               PARAM.SFO reader/writer
  PkgBuilder.cs            debug PKG writer (streaming, multi-threaded)
  DebugKeystream.cs        fast SHA-1 key stream
  DiscConverter.cs         inspect → patch → package pipeline
  DiscScanner.cs           finds PS3 discs in optical drives
src/PS3DiscToPkg/          Avalonia GUI (MVVM)
src/PS3DiscToPkg.Cli/      command-line front end
tests/                     xUnit tests
tools/make_sample_disc.py  creates a fake test disc (used for the screenshots)
tools/verify_pkg.py        independent PKG checker
```

## Credits

- PKG format: the PSL1GHT `tools/ps3py/pkg.py` reference implementation and the PS3 Developer Wiki.
- UI: [Avalonia UI](https://avaloniaui.net/) with the Inter font and the CommunityToolkit.Mvvm library.

## License

[MIT](LICENSE). PlayStation and PS3 are trademarks of Sony Interactive Entertainment. This project is not affiliated with or endorsed by Sony.
