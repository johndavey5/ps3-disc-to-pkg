using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using PS3DiscToPkg.Core.Sources;

namespace PS3DiscToPkg.Core;

/// <summary>Information read from a PS3 disc (PS3_GAME/PARAM.SFO and friends).</summary>
public sealed class GameInfo
{
    public required string TitleId { get; init; }
    public required string Title { get; init; }
    public string Version { get; init; } = "";
    public string AppVersion { get; init; } = "";
    public string Category { get; init; } = "";
    public byte[]? Icon { get; init; }
    public byte[]? Background { get; init; }
    public long TotalSize { get; init; }
    public int FileCount { get; init; }
    public string Region => TitleId.Length >= 3 ? TitleId[2] switch
    {
        'U' => "USA", 'E' => "Europe", 'J' => "Japan", 'A' => "Asia", 'K' => "Korea", 'H' => "Hong Kong", _ => "Unknown",
    } : "Unknown";
}

public sealed class ConvertOptions
{
    /// <summary>Package content ID (36 chars). Generated from the title ID when null/empty.</summary>
    public string? ContentId { get; set; }
    /// <summary>Change PARAM.SFO CATEGORY from DG (disc game) to HG (HDD game) so it boots from the XMB.</summary>
    public bool ConvertToHddGame { get; set; } = true;
    /// <summary>
    /// Install into a separate folder (BLUS31156 -> HDUS31156) instead of the disc's title ID,
    /// so the game's own game data / update folder is left alone. Used when <see cref="ContentId"/> is empty.
    /// </summary>
    public bool UseOwnInstallFolder { get; set; } = true;
    /// <summary>
    /// Optional external EBOOT re-signing command, run before packaging.
    /// Placeholders: {in} = original EBOOT.BIN, {out} = file to write, {contentid}.
    /// Example (scetool): "C:\tools\scetool.exe" --np-content-id={contentid} ... --encrypt {in} {out}
    /// </summary>
    public string? EbootResignCommand { get; set; }
    /// <summary>
    /// Split packages larger than <see cref="PartSize"/> into Game.pkg.66600, .66601, ... so every
    /// part fits on a FAT32 USB drive. Smaller packages are always written as one .pkg.
    /// </summary>
    public bool SplitForFat32 { get; set; } = true;
    public long PartSize { get; set; } = SplitFileStream.DefaultPartSize;
    /// <summary>
    /// Official update packages (from <see cref="GameUpdates.DownloadAsync"/>), oldest first.
    /// Their files are merged over the disc's files, so the PKG installs the updated game.
    /// </summary>
    public IReadOnlyList<string>? UpdatePackages { get; set; }
}

/// <summary>What a conversion produced.</summary>
public sealed record ConvertResult(string ContentId, IReadOnlyList<string> PackageFiles, long PackageSize, string? JoinScript, string? InstallNotes)
{
    public bool IsSplit => PackageFiles.Count > 1;
}

public sealed class SourceEncryptedException(string message) : Exception(message);

public static class DiscConverter
{
    private static readonly Regex TitleIdRx = new("^[A-Z]{4}[0-9]{5}$", RegexOptions.Compiled);

    /// <summary>Reads PARAM.SFO / ICON0.PNG and validates that the data is readable (decrypted).</summary>
    public static GameInfo Inspect(IGameSource src)
    {
        if (!src.Exists("PS3_GAME/PARAM.SFO"))
            throw new InvalidDataException("This is not a PS3 game disc: PS3_GAME/PARAM.SFO was not found.");

        SfoFile sfo;
        try { sfo = SfoFile.Parse(src.ReadAll("PS3_GAME/PARAM.SFO")); }
        catch (InvalidDataException)
        {
            throw new SourceEncryptedException(
                "PARAM.SFO could not be read. The disc data is encrypted - see README 'Reading discs' for how to obtain a decrypted dump.");
        }

        CheckEboot(src);

        var entries = src.List("PS3_GAME");
        return new GameInfo
        {
            TitleId = sfo.GetString("TITLE_ID") ?? "UNKNOWN00",
            Title = (sfo.GetString("TITLE") ?? "Unknown game").Replace('\n', ' '),
            Version = sfo.GetString("VERSION") ?? "",
            AppVersion = sfo.GetString("APP_VER") ?? "",
            Category = sfo.GetString("CATEGORY") ?? "",
            Icon = TryRead(src, "PS3_GAME/ICON0.PNG"),
            Background = TryRead(src, "PS3_GAME/PIC1.PNG"),
            TotalSize = entries.Where(e => !e.IsDirectory).Sum(e => e.Size),
            FileCount = entries.Count(e => !e.IsDirectory),
        };
    }

    private static void CheckEboot(IGameSource src)
    {
        const string eboot = "PS3_GAME/USRDIR/EBOOT.BIN";
        if (!src.Exists(eboot)) throw new InvalidDataException("PS3_GAME/USRDIR/EBOOT.BIN is missing.");
        using var s = src.OpenRead(eboot);
        var magic = new byte[4];
        if (s.Read(magic) != 4 || magic[0] != (byte)'S' || magic[1] != (byte)'C' || magic[2] != (byte)'E' || magic[3] != 0)
            throw new SourceEncryptedException(
                "EBOOT.BIN is not a valid SELF file - the disc data is still encrypted. PC Blu-ray drives cannot decrypt PS3 discs on their own; " +
                "use a decrypted dump (see README 'Reading discs').");
    }

    private static byte[]? TryRead(IGameSource src, string path)
    {
        try { return src.Exists(path) ? src.ReadAll(path) : null; } catch { return null; }
    }

    /// <summary>
    /// Title ID used for the installed HDD game: the disc ID with "HD" as its first two letters
    /// (BLUS31156 -> HDUS31156). Disc games keep their game data and updates in
    /// /dev_hdd0/game/&lt;disc ID&gt; (category GD). Installing the converted game (category HG) into that
    /// same folder makes the game's data check fail with "The game data is corrupted", so the HDD
    /// game gets its own folder. No official PS3 title ID starts with "HD".
    /// </summary>
    public static string HddTitleId(string discTitleId) =>
        discTitleId.Length == 9 ? "HD" + discTitleId[2..] : discTitleId;

    /// <summary>Builds a 36 character content ID, e.g. UP0001-HDUS31156_00-GRANDTHEFTAUTOV0.</summary>
    public static string MakeContentId(GameInfo info, bool ownInstallFolder = true)
    {
        string prefix = info.TitleId.Length >= 3 ? info.TitleId[2] switch
        {
            'E' => "EP0001", 'J' => "JP0001", 'A' or 'H' or 'K' => "HP0001", _ => "UP0001",
        } : "UP0001";
        var label = new string(info.Title.ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).Take(16).ToArray());
        label = label.PadRight(16, '0');
        var titleId = ownInstallFolder ? HddTitleId(info.TitleId) : info.TitleId;
        return $"{prefix}-{titleId}_00-{label}";
    }

    public static bool IsValidContentId(string id) =>
        Regex.IsMatch(id, "^[A-Z]{2}[0-9]{4}-[A-Z]{4}[0-9]{5}_00-[A-Z0-9]{16}$");

    public static string SuggestFileName(GameInfo info)
    {
        var safe = new string(info.Title.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c > 0x7E || "&%^!".Contains(c) ? '_' : c).ToArray()).Trim();
        if (safe.Length > 60) safe = safe[..60].Trim();
        return $"{safe} [{info.TitleId}].pkg";
    }

    /// <summary>Convert the disc into a PKG file (or FAT32-sized parts).</summary>
    public static ConvertResult Convert(
        IGameSource src, string outputPkg, ConvertOptions options,
        IProgress<PkgProgress>? progress = null, Action<string>? log = null, CancellationToken ct = default)
    {
        log ??= _ => { };
        var info = Inspect(src);
        string contentId = string.IsNullOrWhiteSpace(options.ContentId)
            ? MakeContentId(info, options.UseOwnInstallFolder)
            : options.ContentId.Trim().ToUpperInvariant();
        if (!IsValidContentId(contentId))
            throw new ArgumentException($"Invalid content ID '{contentId}'. Expected format XX0000-ABCD12345_00-XXXXXXXXXXXXXXXX.");
        string titleId = contentId.Substring(7, 9);
        if (!TitleIdRx.IsMatch(titleId)) throw new ArgumentException("Content ID contains an invalid title ID.");

        log($"Game: {info.Title} ({info.TitleId}), {info.FileCount} files, {Format.Bytes(info.TotalSize)}");
        log($"Content ID: {contentId}");
        log($"Install folder on PS3: /dev_hdd0/game/{titleId}/");
        if (options.ConvertToHddGame && titleId == info.TitleId)
            log($"Warning: installing into the disc's own folder ({titleId}) is where the game keeps its game data and updates. " +
                "Many games then report \"The game data is corrupted\". Use the separate install folder unless you know this game needs it.");

        // Open official updates (merged over the disc files further down).
        var updates = new List<RetailPkg>();
        foreach (var path in options.UpdatePackages ?? Array.Empty<string>())
        {
            try { updates.Add(new RetailPkg(path)); }
            catch { updates.ForEach(u => u.Dispose()); throw; }
        }
        string? updAppVer = null, updSysVer = null;
        foreach (var u in updates)
        {
            var sfoEntry = u.Entries.FirstOrDefault(e => e.Name.Equals("PARAM.SFO", StringComparison.OrdinalIgnoreCase));
            if (sfoEntry == null) continue;
            var usfo = SfoFile.Parse(u.Read(sfoEntry.Offset, (int)sfoEntry.Size));
            updAppVer = usfo.GetString("APP_VER") ?? updAppVer;
            var sv = usfo.GetString("PS3_SYSTEM_VER");
            if (sv != null && (updSysVer == null || string.CompareOrdinal(sv, updSysVer) > 0)) updSysVer = sv;
        }

        // Patch PARAM.SFO
        var sfo = SfoFile.Parse(src.ReadAll("PS3_GAME/PARAM.SFO"));
        if (updates.Count > 0)
        {
            if (updAppVer != null)
            {
                log($"PARAM.SFO: APP_VER {sfo.GetString("APP_VER")} -> {updAppVer} (updated)");
                sfo.SetString("APP_VER", updAppVer);
            }
            var discSys = sfo.GetString("PS3_SYSTEM_VER");
            if (updSysVer != null && (discSys == null || string.CompareOrdinal(updSysVer, discSys) > 0))
            {
                sfo.SetString("PS3_SYSTEM_VER", updSysVer);
                log($"PARAM.SFO: PS3_SYSTEM_VER -> {updSysVer} (the update needs firmware {Firmware.Pretty(updSysVer)} or newer)");
            }
        }
        if (options.ConvertToHddGame && sfo.GetString("CATEGORY") == "DG")
        {
            sfo.SetString("CATEGORY", "HG");
            log("PARAM.SFO: CATEGORY DG -> HG (bootable HDD game)");
        }
        if (sfo.GetString("TITLE_ID") != titleId)
        {
            sfo.SetString("TITLE_ID", titleId);
            log($"PARAM.SFO: TITLE_ID -> {titleId}");
        }
        var sfoBytes = sfo.ToArray();

        // Optional EBOOT re-sign through an external tool.
        string? tempDir = null;
        string? resignedEboot = null;
        if (!string.IsNullOrWhiteSpace(options.EbootResignCommand))
        {
            tempDir = Path.Combine(Path.GetTempPath(), "ps3disc2pkg_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            var inFile = Path.Combine(tempDir, "EBOOT_ORIG.BIN");
            resignedEboot = Path.Combine(tempDir, "EBOOT.BIN");
            using (var o = File.Create(inFile)) using (var i = src.OpenRead("PS3_GAME/USRDIR/EBOOT.BIN")) i.CopyTo(o);
            RunResign(options.EbootResignCommand!, inFile, resignedEboot, contentId, log);
        }

        try
        {
            var items = new List<PkgItem>();
            foreach (var e in src.List("PS3_GAME"))
            {
                string rel = e.Path["PS3_GAME/".Length..];
                if (e.IsDirectory) { items.Add(new PkgItem { Name = rel, IsDirectory = true }); continue; }

                if (rel.Equals("PARAM.SFO", StringComparison.OrdinalIgnoreCase))
                {
                    items.Add(new PkgItem { Name = "PARAM.SFO", Size = sfoBytes.Length, Open = () => new MemoryStream(sfoBytes, false) });
                }
                else if (resignedEboot != null && rel.Equals("USRDIR/EBOOT.BIN", StringComparison.OrdinalIgnoreCase))
                {
                    var path = resignedEboot;
                    items.Add(new PkgItem
                    {
                        Name = "USRDIR/EBOOT.BIN", Size = new FileInfo(path).Length, Open = () => File.OpenRead(path),
                        Type = IsNpdrmSelf(File.ReadAllBytes(path)) ? PkgItem.TypeNpdrmSelf : PkgItem.TypeRaw,
                    });
                }
                else
                {
                    var p = e.Path;
                    uint type = PkgItem.TypeRaw;
                    if (rel.Equals("USRDIR/EBOOT.BIN", StringComparison.OrdinalIgnoreCase))
                    {
                        using var s = src.OpenRead(p);
                        var head = new byte[0x200];
                        int n = s.Read(head);
                        if (IsNpdrmSelf(head.AsSpan(0, n))) type = PkgItem.TypeNpdrmSelf;
                    }
                    items.Add(new PkgItem { Name = rel, Size = e.Size, Open = () => src.OpenRead(p), Type = type });
                }
            }

            if (updates.Count > 0) MergeUpdates(items, updates, log);

            var dir = Path.GetDirectoryName(Path.GetFullPath(outputPkg))!;
            Directory.CreateDirectory(dir);
            long needed = items.Sum(i => i.Size) + 1024 * 1024 * 16;
            try
            {
                var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(outputPkg))!);
                if (drive.AvailableFreeSpace < needed)
                    throw new IOException($"Not enough free space on {drive.Name}: need {Format.Bytes(needed)}, have {Format.Bytes(drive.AvailableFreeSpace)}.");
            }
            catch (ArgumentException) { /* unknown drive type, ignore */ }

            log($"Writing {Path.GetFileName(outputPkg)} ...");
            var sw = Stopwatch.StartNew();
            IReadOnlyList<string> files;
            long partSize = options.SplitForFat32 ? options.PartSize : long.MaxValue;
            using (var split = new SplitFileStream(outputPkg, partSize))
            {
                PkgBuilder.Build(split, contentId, items, PkgBuilder.ContentType.GameExec, progress, ct);
                files = split.Commit();
            }
            // Remove leftovers of the other format from an earlier run with the same name.
            if (files.Count > 1) { try { File.Delete(outputPkg); } catch { } }
            else SplitFileStream.DeleteFinalParts(outputPkg);

            long size = files.Sum(f => new FileInfo(f).Length);
            log($"Finished in {sw.Elapsed:hh\\:mm\\:ss}. Package size: {Format.Bytes(size)}");

            string? joinScript = null, notes = null;
            var stem = Path.Combine(dir, Path.GetFileNameWithoutExtension(outputPkg));
            joinScript = stem + " - join parts.bat";
            notes = stem + " - HOW TO INSTALL.txt";
            if (files.Count > 1)
            {
                log($"Split into {files.Count} parts for FAT32: {string.Join(", ", files.Select(Path.GetFileName))}");
                File.WriteAllText(joinScript, SplitFileStream.JoinScript(files, Path.GetFileName(outputPkg)));
                File.WriteAllText(notes, InstallNotes(Path.GetFileName(outputPkg), files));
                log($"Wrote \"{Path.GetFileName(notes)}\" and \"{Path.GetFileName(joinScript)}\".");
            }
            else
            {
                // A single file needs no helpers; remove stale ones from an earlier split run.
                try { File.Delete(joinScript); File.Delete(notes); } catch { }
                joinScript = notes = null;
                if (size >= 4L * 1024 * 1024 * 1024)
                    log("Note: the package is larger than 4 GB, so it won't fit on a FAT32 USB drive. Turn on \"Split for FAT32\" or copy it by FTP (see README).");
            }
            return new ConvertResult(contentId, files, size, joinScript, notes);
        }
        finally
        {
            updates.ForEach(u => u.Dispose());
            if (tempDir != null) try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    /// <summary>Overlay the files of each update (oldest first) on the disc's item list.</summary>
    private static void MergeUpdates(List<PkgItem> items, List<RetailPkg> updates, Action<string> log)
    {
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < items.Count; i++) index[items[i].Name] = i;
        var newDirs = new List<PkgItem>();
        var newFiles = new List<PkgItem>();

        void EnsureDir(string name)
        {
            if (name.Length == 0 || index.ContainsKey(name)) return;
            int slash = name.LastIndexOf('/');
            if (slash > 0) EnsureDir(name[..slash]);
            index[name] = -1;
            newDirs.Add(new PkgItem { Name = name, IsDirectory = true });
        }

        foreach (var u in updates)
        {
            int replaced = 0, added = 0;
            foreach (var e in u.Entries)
            {
                var name = e.Name.Trim('/');
                if (name.Length == 0) continue;
                if (e.IsDirectory) { EnsureDir(name); continue; }
                if (name.Equals("PARAM.SFO", StringComparison.OrdinalIgnoreCase)) continue; // merged into the disc's SFO
                int slash = name.LastIndexOf('/');
                if (slash > 0) EnsureDir(name[..slash]);

                var pkg = u;
                var entry = e;
                uint type = PkgItem.TypeRaw;
                if (name.EndsWith("EBOOT.BIN", StringComparison.OrdinalIgnoreCase) && e.Size >= 0x200 &&
                    IsNpdrmSelf(pkg.Read(e.Offset, 0x200)))
                    type = PkgItem.TypeNpdrmSelf;
                var item = new PkgItem { Name = name, Size = e.Size, Open = () => pkg.OpenEntry(entry), Type = type };

                if (index.TryGetValue(name, out int at) && at >= 0) { items[at] = item; replaced++; }
                else
                {
                    var existingNew = newFiles.FindIndex(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (existingNew >= 0) newFiles[existingNew] = item; else { newFiles.Add(item); index[name] = -1; }
                    added++;
                }
            }
            log($"Merged update {Path.GetFileName(u.Path)} (replaced {replaced}, added {added} file(s)).");
        }
        items.AddRange(newDirs);
        items.AddRange(newFiles);
    }

    private static string InstallNotes(string pkgName, IReadOnlyList<string> parts) => $"""
        {pkgName}
        {new string('=', pkgName.Length)}

        This package is larger than 4 GB, so it was split into {parts.Count} parts that each fit on a FAT32 USB drive:
        {string.Join(Environment.NewLine, parts.Select(p => "  " + Path.GetFileName(p)))}

        Keep all parts together and don't rename them.

        OPTION 1 - multiMAN (FAT32 USB)
          1. Copy all the parts to the root of a FAT32 USB drive.
          2. On the PS3, open multiMAN and install the package from its package list.
             multiMAN reads the .66600, .66601, ... parts and joins them for you.

        OPTION 2 - join on your PC, then install
          1. Double-click "{Path.GetFileNameWithoutExtension(pkgName)} - join parts.bat".
             It joins the parts back into "{pkgName}".
          2. Either upload "{pkgName}" by FTP to /dev_hdd0/packages/ and install it from
             Package Manager > Install Package Files > Standard,
             or copy it to the /PKG folder of an exFAT/NTFS USB drive and install it with webMAN MOD + prepISO.

        Note: the PS3's own "Install Package Files" menu does not read split parts directly.

        Created by PS3 Disc to PKG - https://github.com/johndavey5/ps3-disc-to-pkg
        """;

    /// <summary>True if the data starts with a SELF header whose application type is NPDRM (8).</summary>
    public static bool IsNpdrmSelf(ReadOnlySpan<byte> self)
    {
        if (self.Length < 0x40 || !self[..4].SequenceEqual("SCE\0"u8)) return false;
        ulong appInfo = BinaryPrimitives.ReadUInt64BigEndian(self[0x28..]);
        if (appInfo + 0x10 > (ulong)self.Length) return false;
        uint selfType = BinaryPrimitives.ReadUInt32BigEndian(self[((int)appInfo + 0x0C)..]);
        return selfType == 8;
    }

    private static void RunResign(string template, string inFile, string outFile, string contentId, Action<string> log)
    {
        string cmd = template.Replace("{in}", $"\"{inFile}\"").Replace("{out}", $"\"{outFile}\"").Replace("{contentid}", contentId);
        string exe, args;
        if (cmd.StartsWith('"'))
        {
            int end = cmd.IndexOf('"', 1);
            exe = cmd[1..end]; args = cmd[(end + 1)..].Trim();
        }
        else
        {
            int sp = cmd.IndexOf(' ');
            exe = sp < 0 ? cmd : cmd[..sp]; args = sp < 0 ? "" : cmd[(sp + 1)..];
        }
        log($"Re-signing EBOOT.BIN: {Path.GetFileName(exe)} {args}");
        var psi = new ProcessStartInfo(exe, args)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(exe) is { Length: > 0 } d ? d : Environment.CurrentDirectory,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start the EBOOT re-sign tool.");
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        foreach (var line in (stdout.Result + stderr.Result).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            log("  " + line);
        if (p.ExitCode != 0 || !File.Exists(outFile))
            throw new InvalidOperationException($"EBOOT re-sign tool failed (exit code {p.ExitCode}).");
    }
}

public static class Format
{
    public static string Bytes(long b)
    {
        string[] u = { "B", "KB", "MB", "GB", "TB" };
        double v = b; int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{b} B" : $"{v:0.00} {u[i]}";
    }
}
