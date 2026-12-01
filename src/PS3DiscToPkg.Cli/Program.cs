using PS3DiscToPkg.Core;

// Command line front-end. See --help.
if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.WriteLine("""
        usage: ps3disc2pkg-cli <drive|folder|iso> [output.pkg] [options]
               ps3disc2pkg-cli --scan                list PS3 discs in optical drives
               ps3disc2pkg-cli --check-updates <TITLE ID>   show the official updates for a game

        options:
          --key <file|hex>      disc key for encrypted discs/ISOs (.ird, .dkey or 32 hex chars).
                                Without it, keys are looked up in .\keys and Documents\PS3 PKG\keys
          --content-id <id>     custom content ID (XX0000-ABCD12345_00-XXXXXXXXXXXXXXXX)
          --keep-category       don't change CATEGORY DG -> HG
          --same-folder         install into the disc's title ID folder instead of HDxxxxxxx (not recommended)
          --resign "<cmd>"      external EBOOT re-sign command ({in} {out} {contentid})
          --cover               also download cover art and save it next to the PKG
          --update              download the latest official game update and merge it into the PKG
          --no-split            write one .pkg even if it is larger than 4 GB
          --part-size <MiB>     split part size (default: just under 4 GiB, for FAT32)
        """);
    return 1;
}
if (args[0] == "--check-updates" && args.Length > 1)
{
    // Diagnostic: show exactly what the PlayStation update server returns for a title ID.
    try
    {
        var info = await GameUpdates.CheckAsync(args[1].Trim().ToUpperInvariant().Replace("-", ""));
        Console.WriteLine($"Update server: {info.ServerAnswer}");
        if (info.Latest == null) Console.WriteLine("No updates listed.");
        foreach (var p in info.Packages)
            Console.WriteLine($"  v{p.Version}  {Format.Bytes(p.Size),10}  firmware {Firmware.Pretty(p.SystemVersion)}+  {p.Url}");
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine("ERROR: " + ex.Message);
        return 2;
    }
}
if (args[0] == "--scan")
{
    foreach (var d in DiscScanner.Scan()) Console.WriteLine($"{d.Root}\t{d.Label}");
    return 0;
}
var opts = new ConvertOptions();
string? output = null;
DiscKey? key = null;
bool cover = false, update = false;
try
{
    for (int i = 1; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--content-id": opts.ContentId = args[++i]; break;
            case "--keep-category": opts.ConvertToHddGame = false; break;
            case "--same-folder": opts.UseOwnInstallFolder = false; break;
            case "--resign": opts.EbootResignCommand = args[++i]; break;
            case "--cover": cover = true; break;
            case "--update": update = true; break;
            case "--no-split": opts.SplitForFat32 = false; break;
            case "--part-size": opts.PartSize = long.Parse(args[++i]) * 1024 * 1024; break;
            case "--key":
                var k = args[++i];
                key = File.Exists(k) ? DiscKeys.FromFile(k) : DiscKeys.FromHex(k);
                break;
            default: output = args[i]; break;
        }
    }

    var disc = DiscOpener.Open(args[0], key, Console.WriteLine);
    using var src = disc.Source;
    output ??= DiscConverter.SuggestFileName(disc.Info);
    if (update)
    {
        Console.WriteLine($"Checking for updates to {disc.Info.TitleId}...");
        var info = await GameUpdates.CheckAsync(disc.Info.TitleId);
        Console.WriteLine($"Update server: {info.ServerAnswer}");
        if (info.Latest == null) Console.WriteLine("No updates: the disc is already the latest version.");
        else
        {
            Console.WriteLine($"Latest version: {info.Latest.Version} ({info.Packages.Count} update(s), {Format.Bytes(info.TotalSize)})" +
                              (info.RequiredFirmware != null ? $", needs firmware {Firmware.Pretty(info.RequiredFirmware)}+" : ""));
            int lastDl = -1;
            var dlProgress = new Progress<DownloadProgress>(d =>
            {
                int pct = d.BytesTotal > 0 ? (int)(d.BytesDone * 100 / d.BytesTotal) : 0;
                if (pct != lastDl) { lastDl = pct; Console.Write($"\r  [{d.Index + 1}/{d.Count}] {d.FileName} {pct,3}%   "); }
            });
            opts.UpdatePackages = await GameUpdates.DownloadAsync(info, dlProgress, s => Console.WriteLine("\r" + s));
            Console.WriteLine();
        }
    }
    int lastPct = -1;
    var progress = new Progress<PkgProgress>(p =>
    {
        int pct = p.BytesTotal == 0 ? 100 : (int)(p.BytesDone * 100 / p.BytesTotal);
        if (pct != lastPct) { lastPct = pct; Console.Write($"\r{pct,3}%  {p.CurrentFile,-60}"); }
    });
    var result = DiscConverter.Convert(src, output, opts, progress, s => Console.WriteLine("\r" + s));
    Console.WriteLine();
    if (cover)
    {
        var art = await CoverArt.GetAsync(disc.Info.TitleId, Console.WriteLine);
        if (art != null)
        {
            var jpg = Path.ChangeExtension(output, ".jpg");
            File.WriteAllBytes(jpg, art);
            Console.WriteLine($"Cover saved: {jpg}");
        }
    }
    foreach (var f in result.PackageFiles) Console.WriteLine($"OK: {f}");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine("\nERROR: " + ex.Message);
    return 2;
}
