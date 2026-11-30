using PS3DiscToPkg.Core;
using PS3DiscToPkg.Core.Sources;

// Command line front-end: ps3disc2pkg-cli <drive|folder|iso> [output.pkg] [--content-id ID] [--keep-category]
if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.WriteLine("usage: ps3disc2pkg-cli <drive|folder|iso> [output.pkg] [--content-id ID] [--keep-category] [--resign \"cmd {in} {out}\"]");
    Console.WriteLine("       ps3disc2pkg-cli --scan   (list PS3 discs in optical drives)");
    return 1;
}
if (args[0] == "--scan")
{
    foreach (var d in DiscScanner.Scan()) Console.WriteLine($"{d.Root}\t{d.Label}");
    return 0;
}
var opts = new ConvertOptions();
string? output = null;
for (int i = 1; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--content-id": opts.ContentId = args[++i]; break;
        case "--keep-category": opts.ConvertToHddGame = false; break;
        case "--resign": opts.EbootResignCommand = args[++i]; break;
        default: output = args[i]; break;
    }
}
try
{
    using var src = GameSource.Open(args[0]);
    var info = DiscConverter.Inspect(src);
    output ??= DiscConverter.SuggestFileName(info);
    int lastPct = -1;
    var progress = new Progress<PkgProgress>(p =>
    {
        int pct = p.BytesTotal == 0 ? 100 : (int)(p.BytesDone * 100 / p.BytesTotal);
        if (pct != lastPct) { lastPct = pct; Console.Write($"\r{pct,3}%  {p.CurrentFile,-60}"); }
    });
    DiscConverter.Convert(src, output, opts, progress, Console.WriteLine);
    Console.WriteLine();
    Console.WriteLine($"OK: {output}");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine("ERROR: " + ex.Message);
    return 2;
}
