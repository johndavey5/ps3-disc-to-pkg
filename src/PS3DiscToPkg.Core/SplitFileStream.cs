namespace PS3DiscToPkg.Core;

/// <summary>
/// Write-only stream that spreads its data over numbered part files so every part fits on a
/// FAT32 drive (max file size 4 GiB - 1 byte). Parts use the PS3 homebrew naming convention:
/// <c>Game.pkg.66600</c>, <c>Game.pkg.66601</c>, ... (read and joined by multiMAN).
///
/// Parts are written as "*.tmp" files; <see cref="Commit"/> renames them to their final names.
/// If the whole output fits in one part, <see cref="Commit"/> produces a normal, unsplit file.
/// Disposing without committing deletes everything that was written.
/// </summary>
public sealed class SplitFileStream : Stream
{
    /// <summary>4 GiB - 64 KiB: under the FAT32 limit and aligned for fast copies.</summary>
    public const long DefaultPartSize = 4L * 1024 * 1024 * 1024 - 64 * 1024;
    public const int FirstPartNumber = 66600;

    private readonly string _basePath;
    private readonly long _partSize;
    private readonly List<string> _tempParts = new();
    private FileStream? _current;
    private long _currentLength;
    private long _total;
    private bool _committed;

    public SplitFileStream(string basePath, long partSize = DefaultPartSize)
    {
        if (partSize < 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(partSize), "Part size must be at least 1 MiB.");
        _basePath = Path.GetFullPath(basePath);
        _partSize = partSize;
    }

    /// <summary>Final file names after <see cref="Commit"/>.</summary>
    public IReadOnlyList<string> Files { get; private set; } = Array.Empty<string>();

    public static string PartName(string basePath, int index) => $"{basePath}.{FirstPartNumber + index}";

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (_committed) throw new InvalidOperationException("Stream already committed.");
        while (buffer.Length > 0)
        {
            if (_current == null || _currentLength == _partSize) NextPart();
            int n = (int)Math.Min(buffer.Length, _partSize - _currentLength);
            _current!.Write(buffer[..n]);
            _currentLength += n;
            _total += n;
            buffer = buffer[n..];
        }
    }

    private void NextPart()
    {
        _current?.Dispose();
        var tmp = $"{_basePath}.{FirstPartNumber + _tempParts.Count}.tmp";
        _tempParts.Add(tmp);
        _current = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        _currentLength = 0;
    }

    /// <summary>Finish writing and give the parts their final names. Returns the final file list.</summary>
    public IReadOnlyList<string> Commit()
    {
        _current?.Dispose();
        _current = null;
        if (_tempParts.Count == 0) NextPart(); // empty output: still produce a file
        _current?.Dispose();
        _current = null;

        // Remove stale parts from an earlier conversion with the same name.
        DeleteFinalParts(_basePath);

        var final = new List<string>();
        if (_tempParts.Count == 1)
        {
            File.Move(_tempParts[0], _basePath, overwrite: true);
            final.Add(_basePath);
        }
        else
        {
            if (File.Exists(_basePath)) File.Delete(_basePath);
            for (int i = 0; i < _tempParts.Count; i++)
            {
                var name = PartName(_basePath, i);
                File.Move(_tempParts[i], name, overwrite: true);
                final.Add(name);
            }
        }
        _committed = true;
        Files = final;
        return final;
    }

    /// <summary>Delete Game.pkg.66600, .66601, ... left over from an earlier run.</summary>
    public static void DeleteFinalParts(string basePath)
    {
        for (int i = 0; i < 1000; i++)
        {
            var p = PartName(basePath, i);
            if (!File.Exists(p)) break;
            File.Delete(p);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _current?.Dispose();
            _current = null;
            if (!_committed)
                foreach (var t in _tempParts)
                    try { File.Delete(t); } catch { }
        }
        base.Dispose(disposing);
    }

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => _total;
    public override long Position { get => _total; set => throw new NotSupportedException(); }
    public override void Flush() => _current?.Flush();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <summary>
    /// Windows batch file that joins the parts back into one .pkg (for copying to an NTFS/exFAT
    /// drive or uploading by FTP). Uses only built-in commands.
    /// </summary>
    public static string JoinScript(IReadOnlyList<string> parts, string pkgName)
    {
        static string Esc(string name) => name.Replace("%", "%%");   // % expands even inside quotes
        var plus = string.Join(" + ", parts.Select(p => $"\"{Esc(Path.GetFileName(p))}\""));
        pkgName = Esc(pkgName);
        return $"""
            @echo off
            rem Joins the split parts back into one PKG file.
            rem Created by PS3 Disc to PKG. Run it from the folder that holds the parts.
            cd /d "%~dp0"
            echo Joining {parts.Count} parts into "{pkgName}" ...
            copy /b {plus} "{pkgName}"
            if errorlevel 1 (
              echo Joining failed.
            ) else (
              echo Done: {pkgName}
            )
            pause

            """.Replace("\n", "\r\n");
    }
}
