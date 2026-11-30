using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace PS3DiscToPkg.Core.Sources;

/// <summary>Random access to 2048-byte disc sectors.</summary>
public interface ISectorReader : IDisposable
{
    public const int SectorSize = 2048;
    string Description { get; }
    /// <summary>Read <c>buffer.Length / 2048</c> whole sectors starting at <paramref name="sector"/>.</summary>
    void Read(long sector, Span<byte> buffer);
}

/// <summary>Reads sectors from an image file (.iso).</summary>
public sealed class FileSectorReader : ISectorReader
{
    private readonly SafeFileHandle _handle;
    public string Description { get; }

    public FileSectorReader(string path)
    {
        Description = path;
        _handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
    }

    public void Read(long sector, Span<byte> buffer)
    {
        long off = sector * ISectorReader.SectorSize;
        int done = 0;
        while (done < buffer.Length)
        {
            int n = RandomAccess.Read(_handle, buffer[done..], off + done);
            if (n <= 0) throw new EndOfStreamException($"Read past end of image at sector {sector}.");
            done += n;
        }
    }

    public void Dispose() => _handle.Dispose();
}

/// <summary>
/// Reads raw sectors straight from an optical drive (Windows: \\.\E:).
/// Uses a page-aligned native buffer because unbuffered device reads must be sector aligned,
/// and retries failed reads (dirty / scratched discs).
/// </summary>
public sealed unsafe class DriveSectorReader : ISectorReader
{
    private const int MaxSectorsPerRead = 32; // 64 KiB - safe for every drive / driver
    private readonly SafeFileHandle _handle;
    private readonly byte* _buf;
    public string Description { get; }

    public DriveSectorReader(string driveRoot)
    {
        Description = driveRoot;
        string device = OperatingSystem.IsWindows()
            ? @"\\.\" + driveRoot.TrimEnd('\\', '/')     // "E:\" -> "\\.\E:"
            : driveRoot;                                   // e.g. /dev/sr0
        try
        {
            _handle = File.OpenHandle(device, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        }
        catch (UnauthorizedAccessException)
        {
            throw new UnauthorizedAccessException(
                $"Windows refused raw access to {driveRoot}. Close programs that use the drive and try again (running as administrator can help).");
        }
        _buf = (byte*)NativeMemory.AlignedAlloc(MaxSectorsPerRead * ISectorReader.SectorSize, 4096);
    }

    public void Read(long sector, Span<byte> buffer)
    {
        int sectors = buffer.Length / ISectorReader.SectorSize;
        int done = 0;
        while (done < sectors)
        {
            int n = Math.Min(MaxSectorsPerRead, sectors - done);
            var native = new Span<byte>(_buf, n * ISectorReader.SectorSize);
            ReadWithRetry(sector + done, native);
            native.CopyTo(buffer[(done * ISectorReader.SectorSize)..]);
            done += n;
        }
    }

    private void ReadWithRetry(long sector, Span<byte> dst)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                int total = 0;
                while (total < dst.Length)
                {
                    int r = RandomAccess.Read(_handle, dst[total..], sector * ISectorReader.SectorSize + total);
                    if (r <= 0) throw new IOException("The drive returned no data.");
                    total += r;
                }
                return;
            }
            catch (IOException) when (attempt < 5)
            {
                Thread.Sleep(200 * attempt);
            }
            catch (IOException ex)
            {
                throw new IOException($"Could not read sector {sector} from the disc after 5 attempts. Clean the disc and try again. ({ex.Message})", ex);
            }
        }
    }

    private bool _disposed;
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _handle.Dispose();
        NativeMemory.AlignedFree(_buf);
    }
}

/// <summary>
/// Transparently decrypts a PS3 disc.
/// Sector 0 holds the region map: u32 BE count of plain regions at 0x00, then
/// (start, inclusive end) u32 BE pairs from 0x08. Sectors in the gaps between plain
/// regions are AES-128-CBC encrypted with the disc key; the IV is the sector number
/// (big endian, in the last 4 bytes of a 16 byte block).
/// </summary>
public sealed class DecryptingSectorReader : ISectorReader
{
    private readonly ISectorReader _inner;
    private readonly Aes _aes;
    private readonly List<(long Start, long End)> _encrypted = new(); // [Start, End)
    public string Description => _inner.Description;
    public IReadOnlyList<(long Start, long End)> EncryptedRegions => _encrypted;

    public DecryptingSectorReader(ISectorReader inner, byte[] discKey)
    {
        if (discKey.Length != 16) throw new ArgumentException("Disc key must be 16 bytes.");
        _inner = inner;
        _aes = Aes.Create();
        _aes.Key = discKey;

        var sec0 = new byte[ISectorReader.SectorSize];
        inner.Read(0, sec0);
        _encrypted.AddRange(ParseRegionMap(sec0));
    }

    public static List<(long Start, long End)> ParseRegionMap(ReadOnlySpan<byte> sec0)
    {
        uint plain = BinaryPrimitives.ReadUInt32BigEndian(sec0);
        if (plain == 0 || plain > (ISectorReader.SectorSize - 8) / 8)
            throw new InvalidDataException("This disc / image has no PS3 region map in sector 0.");
        var result = new List<(long, long)>();
        long prevEnd = 0;
        for (int i = 0; i < plain; i++)
        {
            long start = BinaryPrimitives.ReadUInt32BigEndian(sec0[(8 + i * 8)..]);
            long end = (long)BinaryPrimitives.ReadUInt32BigEndian(sec0[(12 + i * 8)..]) + 1;
            if (start >= end || (i > 0 && start < prevEnd))
                throw new InvalidDataException("Invalid PS3 region map (overlapping regions).");
            if (i > 0 && prevEnd < start) result.Add((prevEnd, start));
            prevEnd = end;
        }
        return result;
    }

    /// <summary>True if sector 0 looks like a PS3 region map.</summary>
    public static bool HasRegionMap(ISectorReader reader)
    {
        try
        {
            var sec0 = new byte[ISectorReader.SectorSize];
            reader.Read(0, sec0);
            return ParseRegionMap(sec0).Count > 0;
        }
        catch { return false; }
    }

    public void Read(long sector, Span<byte> buffer)
    {
        _inner.Read(sector, buffer);
        int count = buffer.Length / ISectorReader.SectorSize;
        Span<byte> iv = stackalloc byte[16];
        for (int i = 0; i < count; i++)
        {
            long s = sector + i;
            if (!IsEncrypted(s)) continue;
            var data = buffer.Slice(i * ISectorReader.SectorSize, ISectorReader.SectorSize);
            if (!data.ContainsAnyExcept((byte)0)) continue; // empty sector, never encrypted
            iv.Clear();
            BinaryPrimitives.WriteUInt32BigEndian(iv[12..], (uint)s);
            _aes.DecryptCbc(data, iv, data, PaddingMode.None);
        }
    }

    private bool IsEncrypted(long sector)
    {
        foreach (var (start, end) in _encrypted)
            if (sector >= start && sector < end) return true;
        return false;
    }

    public void Dispose()
    {
        _aes.Dispose();
        _inner.Dispose();
    }
}
