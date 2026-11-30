using System.Text;

namespace PS3DiscToPkg.Core.Sources;

/// <summary>
/// Minimal read-only ISO 9660 reader (with Joliet and multi-extent support).
/// Works on any <see cref="ISectorReader"/>: an .iso file, a raw Blu-ray drive, or
/// either of those wrapped in a <see cref="DecryptingSectorReader"/>.
/// </summary>
public sealed class IsoSource : IGameSource
{
    private const int SectorSize = 2048;
    private readonly ISectorReader _reader;
    private readonly Dictionary<string, IsoNode> _nodes = new(StringComparer.OrdinalIgnoreCase);

    private sealed class IsoNode
    {
        public required string Path;
        public bool IsDirectory;
        public long Size;
        public List<(long Lba, long Length)> Extents = new();
        public List<IsoNode> Children = new();
    }

    public IsoSource(string isoPath) : this(new FileSectorReader(isoPath)) { }

    public IsoSource(ISectorReader reader)
    {
        _reader = reader;
        Description = reader.Description;
        try { Load(); }
        catch { reader.Dispose(); throw; }
    }

    /// <summary>The underlying sector reader (lets callers detect decryption etc.).</summary>
    public ISectorReader Reader => _reader;

    public string Description { get; }

    private byte[] ReadSectors(long lba, int count)
    {
        var buf = new byte[count * SectorSize];
        _reader.Read(lba, buf);
        return buf;
    }

    private void Load()
    {
        byte[]? primary = null, joliet = null;
        for (long lba = 16; lba < 64; lba++)
        {
            var vd = ReadSectors(lba, 1);
            if (Encoding.ASCII.GetString(vd, 1, 5) != "CD001")
                throw new InvalidDataException("Not an ISO 9660 image.");
            byte type = vd[0];
            if (type == 255) break;
            if (type == 1) primary = vd;
            if (type == 2 && vd[88] == 0x25 && vd[89] == 0x2F && (vd[90] is 0x40 or 0x43 or 0x45)) joliet = vd;
        }
        var vdUse = joliet ?? primary ?? throw new InvalidDataException("ISO has no primary volume descriptor.");
        bool isJoliet = joliet != null;

        var rootRec = vdUse.AsSpan(156, 34);
        var root = new IsoNode { Path = "", IsDirectory = true };
        root.Extents.Add((ReadU32(rootRec[2..]), ReadU32(rootRec[10..])));
        _nodes[""] = root;
        LoadDir(root, isJoliet, 0);
    }

    private static uint ReadU32(ReadOnlySpan<byte> s) => (uint)(s[0] | s[1] << 8 | s[2] << 16 | s[3] << 24);

    private void LoadDir(IsoNode dir, bool joliet, int depth)
    {
        if (depth > 32) return;
        var (lba, len) = dir.Extents[0];
        var data = ReadSectors(lba, (int)((len + SectorSize - 1) / SectorSize));
        int pos = 0;
        IsoNode? pendingMulti = null;
        while (pos < len)
        {
            int recLen = data[pos];
            if (recLen == 0)
            {
                // Records never span sectors: skip to the next sector.
                pos = (pos / SectorSize + 1) * SectorSize;
                continue;
            }
            var rec = data.AsSpan(pos, recLen);
            uint extLba = ReadU32(rec[2..]);
            uint extLen = ReadU32(rec[10..]);
            byte flags = rec[25];
            int nameLen = rec[32];
            var nameBytes = rec.Slice(33, nameLen);
            pos += recLen;

            if (nameLen == 1 && (nameBytes[0] == 0 || nameBytes[0] == 1)) continue; // "." / ".."

            string name = joliet ? Encoding.BigEndianUnicode.GetString(nameBytes) : Encoding.ASCII.GetString(nameBytes);
            int semi = name.IndexOf(';');
            if (semi >= 0) name = name[..semi];
            if (!joliet && name.EndsWith('.')) name = name[..^1];

            bool isDir = (flags & 0x02) != 0;
            string path = dir.Path.Length == 0 ? name : dir.Path + "/" + name;

            IsoNode node;
            if (pendingMulti != null && pendingMulti.Path == path)
            {
                node = pendingMulti; // continuation of a >4GB multi-extent file
            }
            else
            {
                node = new IsoNode { Path = path, IsDirectory = isDir };
                dir.Children.Add(node);
                _nodes[path] = node;
            }
            node.Extents.Add((extLba, extLen));
            if (!isDir) node.Size += extLen;
            pendingMulti = (flags & 0x80) != 0 ? node : null;
        }

        foreach (var child in dir.Children.Where(c => c.IsDirectory))
            LoadDir(child, joliet, depth + 1);
    }

    private IsoNode? Find(string path) => _nodes.GetValueOrDefault(path.Trim('/'));

    public bool Exists(string path) => Find(path) != null;

    public Stream OpenRead(string path)
    {
        var node = Find(path);
        if (node == null || node.IsDirectory) throw new FileNotFoundException("File not found in ISO", path);
        return new ExtentStream(_reader, node.Extents);
    }

    public IReadOnlyList<SourceEntry> List(string directory)
    {
        var start = Find(directory) ?? throw new DirectoryNotFoundException(directory);
        var result = new List<SourceEntry>();
        void Walk(IsoNode d)
        {
            foreach (var f in d.Children.Where(c => !c.IsDirectory).OrderBy(c => c.Path, StringComparer.Ordinal))
                result.Add(new SourceEntry(f.Path, f.Size, false));
            foreach (var c in d.Children.Where(c => c.IsDirectory).OrderBy(c => c.Path, StringComparer.Ordinal))
            {
                result.Add(new SourceEntry(c.Path, 0, true));
                Walk(c);
            }
        }
        Walk(start);
        return result;
    }

    public void Dispose() => _reader.Dispose();

    /// <summary>Read-only stream over a list of ISO extents (reads whole sectors, up to 1 MiB at a time).</summary>
    private sealed class ExtentStream : Stream
    {
        private const int ChunkSectors = 512;
        private readonly ISectorReader _reader;
        private readonly List<(long Lba, long Length)> _extents;
        private readonly long _length;
        private readonly byte[] _chunk = new byte[ChunkSectors * SectorSize];
        private long _chunkSector = -1;
        private int _chunkCount;
        private long _pos;

        public ExtentStream(ISectorReader reader, List<(long, long)> extents)
        {
            _reader = reader;
            _extents = extents;
            _length = extents.Sum(e => e.Item2);
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_pos >= _length || buffer.Length == 0) return 0;
            long rel = _pos;
            foreach (var (lba, len) in _extents)
            {
                if (rel < len)
                {
                    long sector = lba + rel / SectorSize;
                    int inSector = (int)(rel % SectorSize);
                    if (sector < _chunkSector || sector >= _chunkSector + _chunkCount)
                    {
                        long extentSectors = (len + SectorSize - 1) / SectorSize;
                        _chunkCount = (int)Math.Min(ChunkSectors, lba + extentSectors - sector);
                        _reader.Read(sector, _chunk.AsSpan(0, _chunkCount * SectorSize));
                        _chunkSector = sector;
                    }
                    int chunkOff = (int)(sector - _chunkSector) * SectorSize + inSector;
                    int n = (int)Math.Min(Math.Min(buffer.Length, len - rel), _chunkCount * SectorSize - chunkOff);
                    _chunk.AsSpan(chunkOff, n).CopyTo(buffer);
                    _pos += n;
                    return n;
                }
                rel -= len;
            }
            return 0;
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position { get => _pos; set => _pos = value; }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => _pos = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _pos + offset,
            _ => _length + offset,
        };
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
