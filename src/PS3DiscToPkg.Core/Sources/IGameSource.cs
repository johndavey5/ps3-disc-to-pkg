namespace PS3DiscToPkg.Core.Sources;

/// <summary>A file or directory inside a PS3 disc image / folder.</summary>
public sealed record SourceEntry(string Path, long Size, bool IsDirectory);

/// <summary>
/// Abstraction over anything that contains a PS3 disc layout
/// (PS3_DISC.SFB + PS3_GAME/...): a physical drive, a folder (JB dump) or an ISO.
/// Paths always use '/' separators and are relative to the disc root.
/// </summary>
public interface IGameSource : IDisposable
{
    string Description { get; }
    bool Exists(string path);
    Stream OpenRead(string path);
    /// <summary>Recursively list everything under <paramref name="directory"/> (paths relative to disc root).</summary>
    IReadOnlyList<SourceEntry> List(string directory);
}

public static class GameSource
{
    /// <summary>Open a drive letter, folder or .iso file as a game source.</summary>
    public static IGameSource Open(string path)
    {
        if (File.Exists(path) && path.EndsWith(".iso", StringComparison.OrdinalIgnoreCase))
            return new IsoSource(path);
        if (Directory.Exists(path))
        {
            // Allow the user to pick the PS3_GAME folder itself.
            var dir = new DirectoryInfo(path);
            if (dir.Name.Equals("PS3_GAME", StringComparison.OrdinalIgnoreCase) && dir.Parent != null)
                return new FolderSource(dir.Parent.FullName);
            return new FolderSource(path);
        }
        throw new FileNotFoundException("Source not found. Choose a disc drive, a game folder or a .iso file.", path);
    }

    public static byte[] ReadAll(this IGameSource src, string path)
    {
        using var s = src.OpenRead(path);
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }
}
