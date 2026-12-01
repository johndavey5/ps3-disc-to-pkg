using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace PS3DiscToPkg.Core;

/// <summary>
/// Read-only access to an official ("retail", finalized) PS3 PKG such as a game update.
///
/// Header (big endian): magic 7F 50 4B 47, u16 revision (0x8000 = retail), u16 type (1 = PS3),
/// ..., item count @0x14, data offset @0x20, data size @0x28, content id @0x30, data IV @0x70.
/// The data area is AES-128-CTR encrypted with the public PS3 package key; the counter starts
/// at the 16 byte IV (big-endian integer) and increases by one per 16 byte block.
/// The data area holds 0x20 byte item records (name offset/size, data offset/size, flags),
/// then the names and the file contents - the same layout as debug packages.
/// </summary>
public sealed class RetailPkg : IDisposable
{
    private static readonly byte[] Ps3PkgKey = Convert.FromHexString("2E7B71D7C9C9A14EA3221F188828B8F8");

    public sealed record Entry(string Name, long Offset, long Size, uint Flags)
    {
        public bool IsDirectory => (Flags & 0xFF) is 0x04 or 0x12;
    }

    private readonly FileStream _fs;
    private readonly byte[] _iv;
    private readonly long _dataOffset;
    public string Path { get; }
    public string ContentId { get; }
    public IReadOnlyList<Entry> Entries { get; }

    public RetailPkg(string path)
    {
        Path = path;
        _fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        try
        {
            var h = new byte[0x80];
            _fs.ReadExactly(h);
            if (BinaryPrimitives.ReadUInt32BigEndian(h) != 0x7F504B47) throw new InvalidDataException("Not a PKG file.");
            ushort revision = BinaryPrimitives.ReadUInt16BigEndian(h.AsSpan(4));
            ushort type = BinaryPrimitives.ReadUInt16BigEndian(h.AsSpan(6));
            if (type != 1) throw new InvalidDataException("Not a PS3 package.");
            if ((revision & 0x8000) == 0) throw new InvalidDataException("Not an official (retail) package.");
            uint count = BinaryPrimitives.ReadUInt32BigEndian(h.AsSpan(0x14));
            _dataOffset = (long)BinaryPrimitives.ReadUInt64BigEndian(h.AsSpan(0x20));
            long dataSize = (long)BinaryPrimitives.ReadUInt64BigEndian(h.AsSpan(0x28));
            ContentId = Encoding.ASCII.GetString(h, 0x30, 0x24).TrimEnd('\0');
            _iv = h.AsSpan(0x70, 16).ToArray();
            if (count > 1_000_000) throw new InvalidDataException("Implausible item count.");

            var table = Read(0, (int)(count * 0x20));
            var list = new List<Entry>();
            for (int i = 0; i < count; i++)
            {
                var e = table.AsSpan(i * 0x20, 0x20);
                long nameOff = BinaryPrimitives.ReadUInt32BigEndian(e);
                int nameLen = (int)BinaryPrimitives.ReadUInt32BigEndian(e[4..]);
                long off = (long)BinaryPrimitives.ReadUInt64BigEndian(e[8..]);
                long size = (long)BinaryPrimitives.ReadUInt64BigEndian(e[16..]);
                uint flags = BinaryPrimitives.ReadUInt32BigEndian(e[24..]);
                if (nameLen is <= 0 or > 1024 || off + size > dataSize) throw new InvalidDataException("Corrupt PKG item table.");
                var name = Encoding.UTF8.GetString(Read(nameOff, nameLen)).TrimEnd('\0').Replace('\\', '/');
                list.Add(new Entry(name, off, size, flags));
            }
            Entries = list;
        }
        catch
        {
            _fs.Dispose();
            throw;
        }
    }

    /// <summary>Decrypt <paramref name="length"/> bytes at <paramref name="offset"/> of the data area.</summary>
    public byte[] Read(long offset, int length)
    {
        var buf = new byte[length];
        ReadInto(offset, buf);
        return buf;
    }

    private readonly object _lock = new();

    internal void ReadInto(long offset, Span<byte> dst)
    {
        long start = offset & ~15L;
        int skip = (int)(offset - start);
        int total = skip + dst.Length;
        int padded = (total + 15) & ~15;
        var raw = new byte[padded];
        lock (_lock)
        {
            _fs.Position = _dataOffset + start;
            _fs.ReadAtLeast(raw, total, throwOnEndOfStream: true);
        }
        CtrXor(_iv, raw, start / 16);
        raw.AsSpan(skip, dst.Length).CopyTo(dst);
    }

    /// <summary>XOR the buffer with the AES-CTR key stream starting at block <paramref name="block"/>.</summary>
    private static void CtrXor(byte[] iv, byte[] buf, long block)
    {
        int blocks = buf.Length / 16;
        var counters = new byte[blocks * 16];
        UInt128 ctr = BinaryPrimitives.ReadUInt128BigEndian(iv) + (UInt128)(ulong)block;
        for (int b = 0; b < blocks; b++, ctr++)
            BinaryPrimitives.WriteUInt128BigEndian(counters.AsSpan(b * 16), ctr);
        using var aes = Aes.Create();
        aes.Key = Ps3PkgKey;
        var ks = aes.EncryptEcb(counters, PaddingMode.None);
        for (int i = 0; i < buf.Length; i++) buf[i] ^= ks[i];
    }

    /// <summary>A forward-reading stream over one decrypted item.</summary>
    public Stream OpenEntry(Entry e) => new EntryStream(this, e);

    public void Dispose() => _fs.Dispose();

    private sealed class EntryStream(RetailPkg pkg, Entry entry) : Stream
    {
        private long _pos;
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            int n = (int)Math.Min(Math.Min(buffer.Length, entry.Size - _pos), 4 << 20);
            if (n <= 0) return 0;
            pkg.ReadInto(entry.Offset + _pos, buffer[..n]);
            _pos += n;
            return n;
        }
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => entry.Size;
        public override long Position { get => _pos; set => _pos = value; }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => _pos = origin switch
        {
            SeekOrigin.Begin => offset, SeekOrigin.Current => _pos + offset, _ => entry.Size + offset,
        };
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>Create a retail-format package (used by the test-suite to simulate Sony updates).</summary>
    public static void WriteTestPackage(string path, string contentId, IReadOnlyList<(string Name, byte[]? Data)> items)
    {
        static long A16(long v) => (v + 15) & ~15L;
        long off = 0x20L * items.Count;
        var nameOffs = new List<long>();
        foreach (var it in items) { nameOffs.Add(off); off += A16(Encoding.UTF8.GetByteCount(it.Name)); }
        var dataOffs = new List<long>();
        foreach (var it in items) { dataOffs.Add(off); off += A16(it.Data?.Length ?? 0); }
        var data = new byte[off];
        for (int i = 0; i < items.Count; i++)
        {
            var e = data.AsSpan(i * 0x20, 0x20);
            var nb = Encoding.UTF8.GetBytes(items[i].Name);
            BinaryPrimitives.WriteUInt32BigEndian(e, (uint)nameOffs[i]);
            BinaryPrimitives.WriteUInt32BigEndian(e[4..], (uint)nb.Length);
            BinaryPrimitives.WriteUInt64BigEndian(e[8..], (ulong)dataOffs[i]);
            BinaryPrimitives.WriteUInt64BigEndian(e[16..], (ulong)(items[i].Data?.Length ?? 0));
            BinaryPrimitives.WriteUInt32BigEndian(e[24..], items[i].Data == null ? 0x80000004u : 0x80000003u);
            nb.CopyTo(data, nameOffs[i]);
            items[i].Data?.CopyTo(data, dataOffs[i]);
        }
        var iv = RandomNumberGenerator.GetBytes(16);
        var h = new byte[0xC0];
        BinaryPrimitives.WriteUInt32BigEndian(h, 0x7F504B47);
        BinaryPrimitives.WriteUInt16BigEndian(h.AsSpan(4), 0x8000);
        BinaryPrimitives.WriteUInt16BigEndian(h.AsSpan(6), 1);
        BinaryPrimitives.WriteUInt32BigEndian(h.AsSpan(0x14), (uint)items.Count);
        BinaryPrimitives.WriteUInt64BigEndian(h.AsSpan(0x18), (ulong)(0xC0 + data.Length + 0x60));
        BinaryPrimitives.WriteUInt64BigEndian(h.AsSpan(0x20), 0xC0);
        BinaryPrimitives.WriteUInt64BigEndian(h.AsSpan(0x28), (ulong)data.Length);
        Encoding.ASCII.GetBytes(contentId).CopyTo(h, 0x30);
        iv.CopyTo(h, 0x70);
        var enc = new byte[(data.Length + 15) & ~15];
        data.CopyTo(enc, 0);
        CtrXor(iv, enc, 0);
        using var fs = File.Create(path);
        fs.Write(h);
        fs.Write(enc, 0, data.Length);
        fs.Write(new byte[0x60]);
    }
}
