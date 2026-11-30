using PS3DiscToPkg.Core;

// Command line front-end. See --help.
if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.WriteLine("""
        usage: ps3disc2pkg-cli <drive|folder|iso> [output.pkg] [options]
               ps3disc2pkg-cli --scan                list PS3 discs in optical drives

        options:
          --key <file|hex>      disc key for encrypted discs/ISOs (.ird, .dkey or 32 hex chars).
                                Without it, keys are looked up in .\keys and Documents\PS3 PKG\keys
          --content-id <id>     custom content ID (XX0000-ABCD12345_00-XXXXXXXXXXXXXXXX)
          --keep-category       don't change CATEGORY DG -> HG
          --resign "<cmd>"      external EBOOT re-sign command ({in} {out} {contentid})
          --cover               also download cover art and save it next to the PKG
        """);
    return 1;
}
if (args[0] == "--scan")
{
    foreach (var d in DiscScanner.Scan()) Console.WriteLine($"{d.Root}\t{d.Label}");
    return 0;
}
var opts = new ConvertOptions();
string? output = null;
DiscKey? key = null;
bool cover = false;
try
{
    for (int i = 1; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--content-id": opts.ContentId = args[++i]; break;
            case "--keep-category": opts.ConvertToHddGame = false; break;
            case "--resign": opts.EbootResignCommand = args[++i]; break;
            case "--cover": cover = true; break;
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
    int lastPct = -1;
    var progress = new Progress<PkgProgress>(p =>
    {
        int pct = p.BytesTotal == 0 ? 100 : (int)(p.BytesDone * 100 / p.BytesTotal);
        if (pct != lastPct) { lastPct = pct; Console.Write($"\r{pct,3}%  {p.CurrentFile,-60}"); }
    });
    DiscConverter.Convert(src, output, opts, progress, s => Console.WriteLine("\r" + s));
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
    Console.WriteLine($"OK: {output}");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine("\nERROR: " + ex.Message);
    return 2;
}
