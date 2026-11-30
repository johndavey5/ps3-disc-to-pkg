using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace PS3DiscToPkg.Core;

/// <summary>One item (file or directory) to place inside the package.</summary>
public sealed class PkgItem
{
    public const uint TypeNpdrmSelf = 0x1;
    public const uint TypeRaw = 0x3;
    public const uint TypeDirectory = 0x4;
    public const uint OverwriteAllowed = 0x80000000;

    /// <summary>Path inside the package, relative to the install folder (e.g. "USRDIR/EBOOT.BIN").</summary>
    public required string Name { get; init; }
    public long Size { get; init; }
    public bool IsDirectory { get; init; }
    public uint Type { get; set; } = TypeRaw;
    /// <summary>Opens the file contents. Not used for directories.</summary>
    public Func<Stream>? Open { get; init; }

    internal byte[] NameBytes => Encoding.UTF8.GetBytes(Name);
    internal ulong NameOffset;
    internal ulong DataOffset;
}

public sealed record PkgProgress(long BytesDone, long BytesTotal, string CurrentFile);

/// <summary>
/// Builds PS3 "debug" (fake-signed) PKG files, the format installed by
/// Custom Firmware / PS3HEN through "Install Package Files".
///
/// Layout (all big endian):
///   0x000 header (0x80)         magic, counts, sizes, content id, QA digest, K-licensee
///   0x080 header digest (0x40)
///   0x0C0 metadata (0x40)       DRM type, content type, package flags, ...
///   0x100 metadata digest (0x40)
///   0x140 encrypted data        item table + names + file data (16 byte aligned)
///   end   0x60 trailer
///
/// Debug encryption: for every 16 byte block i of the data area the key stream is
/// SHA1(ctx)[0..16] where ctx = QA[0..8] x2 | QA[8..16] x2 | 0x18 zero bytes | u64 BE i.
/// The format follows the PSL1GHT "pkg.py" reference implementation.
/// </summary>
public static class PkgBuilder
{
    private const int HeaderSize = 0x80;
    private const int DataOffset = 0x140;
    private const int TrailerSize = 0x60;
    private const int ChunkSize = 8 << 20;

    public enum ContentType : uint { GameData = 4, GameExec = 5 }

    public static void Build(
        Stream output,
        string contentId,
        IReadOnlyList<PkgItem> items,
        ContentType contentType = ContentType.GameExec,
        IProgress<PkgProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (Encoding.ASCII.GetByteCount(contentId) > 0x30) throw new ArgumentException("Content ID too long", nameof(contentId));

        // ---- layout of the (plain) data area ----
        ulong off = (ulong)(0x20 * items.Count);
        foreach (var it in items)
        {
            it.NameOffset = off;
            off += Align16((ulong)it.NameBytes.Length);
        }
        foreach (var it in items)
        {
            it.DataOffset = off;
            if (!it.IsDirectory) off += Align16((ulong)it.Size);
        }
        ulong dataSize = off;

        if (items.Count == 0) throw new ArgumentException("Package must contain at least one item", nameof(items));
        var table = new byte[(int)Align16Table(items)];
        int tPos = 0;
        foreach (var it in items)
        {
            var e = table.AsSpan(tPos, 0x20);
            BinaryPrimitives.WriteUInt32BigEndian(e, (uint)it.NameOffset);
            BinaryPrimitives.WriteUInt32BigEndian(e[4..], (uint)it.NameBytes.Length);
            BinaryPrimitives.WriteUInt64BigEndian(e[8..], it.IsDirectory ? 0 : it.DataOffset);
            BinaryPrimitives.WriteUInt64BigEndian(e[16..], it.IsDirectory ? 0 : (ulong)it.Size);
            BinaryPrimitives.WriteUInt32BigEndian(e[24..], PkgItem.OverwriteAllowed | (it.IsDirectory ? PkgItem.TypeDirectory : it.Type));
            tPos += 0x20;
        }
        foreach (var it in items)
        {
            it.NameBytes.CopyTo(table, (int)it.NameOffset);
        }

        // ---- header ----
        var header = new byte[HeaderSize];
        var h = header.AsSpan();
        BinaryPrimitives.WriteUInt32BigEndian(h, 0x7F504B47);             // "\x7FPKG"
        BinaryPrimitives.WriteUInt32BigEndian(h[0x04..], 0x00000001);      // revision 0x0000 (debug), type 0x0001 (PS3)
        BinaryPrimitives.WriteUInt32BigEndian(h[0x08..], 0xC0);            // metadata offset
        BinaryPrimitives.WriteUInt32BigEndian(h[0x0C..], 5);               // metadata count
        BinaryPrimitives.WriteUInt32BigEndian(h[0x10..], HeaderSize);      // header size
        BinaryPrimitives.WriteUInt32BigEndian(h[0x14..], (uint)items.Count);
        BinaryPrimitives.WriteUInt64BigEndian(h[0x18..], dataSize + DataOffset + TrailerSize);
        BinaryPrimitives.WriteUInt64BigEndian(h[0x20..], DataOffset);
        BinaryPrimitives.WriteUInt64BigEndian(h[0x28..], dataSize);
        Encoding.ASCII.GetBytes(contentId).CopyTo(h[0x30..]);

        // QA digest: only used as the debug key, so derive it from the header + item table.
        using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA1))
        {
            sha.AppendData(header);
            sha.AppendData(table);
            sha.GetHashAndReset().AsSpan(0, 16).CopyTo(h[0x60..]);
        }
        var qa = header.AsSpan(0x60, 16).ToArray();
        // K-licensee: 16 zero bytes encrypted with block counter 0xFFFFFFFFFFFFFFFF.
        Crypt(qa, new byte[16], 0, 16, ulong.MaxValue).CopyTo(h[0x70..]);

        // ---- metadata ----
        var meta = new byte[0x40];
        var m = meta.AsSpan();
        uint[] words = { 1, 4, 3 /*DRM: free*/, 2, 4, (uint)contentType, 3, 4, 0x0E /*package flags*/, 4, 8 };
        for (int i = 0; i < words.Length; i++) BinaryPrimitives.WriteUInt32BigEndian(m[(i * 4)..], words[i]);
        // 0x2C: secondary version (u16) + unk (u16), 0x30: data size (u32)
        BinaryPrimitives.WriteUInt32BigEndian(m[0x30..], (uint)(dataSize & 0xFFFFFFFF));
        BinaryPrimitives.WriteUInt32BigEndian(m[0x34..], 5);
        BinaryPrimitives.WriteUInt32BigEndian(m[0x38..], 4);
        BinaryPrimitives.WriteUInt16BigEndian(m[0x3C..], 0x1061);           // packaged by (make_package_npdrm rev)
        BinaryPrimitives.WriteUInt16BigEndian(m[0x3E..], 0);                // package version

        var headerSha = SHA1.HashData(header).AsSpan(3, 16).ToArray();
        var metaSha = SHA1.HashData(meta).AsSpan(3, 16).ToArray();
        var metaPadEnc = Crypt(metaSha, new byte[0x30], 0, 0x30, 0);
        var metaPadEnc2 = Crypt(headerSha, metaPadEnc, 0, 0x30, 0);

        output.Write(header);
        output.Write(headerSha);
        output.Write(metaPadEnc2);
        output.Write(meta);
        output.Write(metaSha);
        output.Write(metaPadEnc);

        // ---- encrypted data area ----
        var writer = new EncryptingWriter(output, qa);
        long total = (long)dataSize;
        writer.Write(table, table.Length);

        var buffer = ArrayPool<byte>.Shared.Rent(ChunkSize);
        try
        {
            foreach (var it in items)
            {
                if (it.IsDirectory) continue;
                ct.ThrowIfCancellationRequested();
                progress?.Report(new PkgProgress(writer.Written, total, it.Name));
                using var src = it.Open!();
                long remaining = it.Size;
                while (remaining > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    int want = (int)Math.Min(ChunkSize, remaining);
                    int got = ReadFull(src, buffer, want);
                    if (got != want)
                        throw new IOException($"Unexpected end of file while reading {it.Name} (the disc may be dirty or damaged).");
                    writer.Write(buffer, got);
                    remaining -= got;
                    progress?.Report(new PkgProgress(writer.Written, total, it.Name));
                }
                int pad = (int)(Align16((ulong)it.Size) - (ulong)it.Size);
                if (pad > 0) writer.Write(new byte[pad], pad);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        writer.Flush();
        if (writer.Written != total) throw new InvalidOperationException("Internal error: data size mismatch.");
        output.Write(new byte[TrailerSize]);
        progress?.Report(new PkgProgress(total, total, "Done"));
    }

    private static ulong Align16Table(IReadOnlyList<PkgItem> items)
    {
        ulong size = (ulong)(0x20 * items.Count);
        foreach (var it in items) size += Align16((ulong)it.NameBytes.Length);
        return size;
    }

    private static ulong Align16(ulong v) => (v + 15) & ~15UL;

    private static int ReadFull(Stream s, byte[] buf, int count)
    {
        int total = 0;
        while (total < count)
        {
            int n = s.Read(buf, total, count - total);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }

    /// <summary>XOR <paramref name="data"/> with the debug key stream, starting at block <paramref name="firstBlock"/>.</summary>
    public static byte[] Crypt(byte[] key16, byte[] data, int offset, int length, ulong firstBlock)
    {
        var outBuf = new byte[length];
        Array.Copy(data, offset, outBuf, 0, length);
        CryptInPlace(key16, outBuf, length, firstBlock);
        return outBuf;
    }

    /// <summary>In-place, multi-threaded debug PKG crypt (same operation encrypts and decrypts).</summary>
    public static void CryptInPlace(byte[] key16, byte[] buf, int length, ulong firstBlock)
    {
        int blocks = (length + 15) / 16;
        const int blocksPerTask = 4096; // 64 KiB per work item
        int tasks = (blocks + blocksPerTask - 1) / blocksPerTask;

        var ks = new DebugKeystream(key16);
        void Work(int t)
        {
            Span<byte> hash = stackalloc byte[16];
            int b0 = t * blocksPerTask, b1 = Math.Min(blocks, b0 + blocksPerTask);
            for (int b = b0; b < b1; b++)
            {
                ks.Block(firstBlock + (ulong)b, hash);
                int p = b * 16, n = Math.Min(16, length - p);
                for (int i = 0; i < n; i++) buf[p + i] ^= hash[i];
            }
        }

        if (tasks <= 1) Work(0);
        else Parallel.For(0, tasks, Work);
    }

    /// <summary>Buffers plaintext into 16-byte aligned chunks, encrypts and writes it.</summary>
    private sealed class EncryptingWriter
    {
        private readonly Stream _out;
        private readonly byte[] _key;
        private readonly byte[] _buf = new byte[ChunkSize];
        private int _fill;
        public long Written { get; private set; } // plaintext bytes accepted

        public EncryptingWriter(Stream output, byte[] key) { _out = output; _key = key; }

        public void Write(byte[] data, int count)
        {
            int pos = 0;
            while (pos < count)
            {
                int n = Math.Min(count - pos, _buf.Length - _fill);
                Buffer.BlockCopy(data, pos, _buf, _fill, n);
                _fill += n; pos += n; Written += n;
                if (_fill == _buf.Length) FlushBuffer();
            }
        }

        private long _encrypted;
        private void FlushBuffer()
        {
            if (_fill == 0) return;
            // _encrypted is always a multiple of ChunkSize (and therefore of 16) here,
            // except for the final flush.
            CryptInPlace(_key, _buf, _fill, (ulong)(_encrypted / 16));
            _out.Write(_buf, 0, _fill);
            _encrypted += _fill;
            _fill = 0;
        }

        public void Flush() => FlushBuffer();
    }
}
