namespace PS3DiscToPkg.Core.Sources;

/// <summary>A disc drive (e.g. "E:\") or a folder holding a decrypted disc dump.</summary>
public sealed class FolderSource : IGameSource
{
    private readonly string _root;

    public FolderSource(string root)
    {
        _root = Path.GetFullPath(root);
        Description = root;
    }

    public string Description { get; }

    private string Full(string rel)
    {
        // Disc file systems are case-insensitive; on Linux resolve each segment case-insensitively.
        var current = _root;
        foreach (var part in rel.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var direct = Path.Combine(current, part);
            if (File.Exists(direct) || Directory.Exists(direct)) { current = direct; continue; }
            var match = Directory.Exists(current)
                ? Directory.EnumerateFileSystemEntries(current)
                    .FirstOrDefault(p => string.Equals(Path.GetFileName(p), part, StringComparison.OrdinalIgnoreCase))
                : null;
            current = match ?? direct;
        }
        return current;
    }

    public bool Exists(string path) { var f = Full(path); return File.Exists(f) || Directory.Exists(f); }

    public Stream OpenRead(string path) =>
        new FileStream(Full(path), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);

    public IReadOnlyList<SourceEntry> List(string directory)
    {
        var baseDir = Full(directory);
        var result = new List<SourceEntry>();
        void Walk(string dir, string rel)
        {
            foreach (var f in Directory.EnumerateFiles(dir).OrderBy(x => x, StringComparer.Ordinal))
                result.Add(new SourceEntry(rel + Path.GetFileName(f), new FileInfo(f).Length, false));
            foreach (var d in Directory.EnumerateDirectories(dir).OrderBy(x => x, StringComparer.Ordinal))
            {
                var r = rel + Path.GetFileName(d);
                result.Add(new SourceEntry(r, 0, true));
                Walk(d, r + "/");
            }
        }
        Walk(baseDir, directory.TrimEnd('/') + "/");
        return result;
    }

    public void Dispose() { }
}
