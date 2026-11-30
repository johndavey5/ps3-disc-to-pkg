using System.Buffers.Binary;
using System.Text;

namespace PS3DiscToPkg.Core;

/// <summary>Format of a single PARAM.SFO value.</summary>
public enum SfoFormat : ushort
{
    Utf8Special = 0x0004, // UTF-8, not null terminated
    Utf8 = 0x0204,        // UTF-8, null terminated
    Int32 = 0x0404,
}

public sealed class SfoEntry
{
    public required string Key { get; init; }
    public SfoFormat Format { get; set; }
    /// <summary>Raw value bytes (without padding).</summary>
    public byte[] Data { get; set; } = Array.Empty<byte>();
    /// <summary>Reserved space for the value in the data table.</summary>
    public int MaxLength { get; set; }

    public string AsString() => Format == SfoFormat.Int32
        ? AsInt().ToString()
        : Encoding.UTF8.GetString(Data).TrimEnd('\0');

    public int AsInt() => Data.Length >= 4 ? BinaryPrimitives.ReadInt32LittleEndian(Data) : 0;
}

/// <summary>
/// Reader/writer for the PlayStation 3 PARAM.SFO metadata format.
/// All integers are little endian.
/// </summary>
public sealed class SfoFile
{
    private const uint Magic = 0x46535000; // "\0PSF"
    public uint Version { get; set; } = 0x0101;
    public List<SfoEntry> Entries { get; } = new();

    public SfoEntry? this[string key] => Entries.FirstOrDefault(e => e.Key == key);

    public string? GetString(string key) => this[key]?.AsString();

    public static SfoFile Parse(ReadOnlySpan<byte> buf)
    {
        if (buf.Length < 20 || BinaryPrimitives.ReadUInt32LittleEndian(buf) != Magic)
            throw new InvalidDataException("Not a valid PARAM.SFO file (bad magic). The disc data may still be encrypted.");

        var sfo = new SfoFile { Version = BinaryPrimitives.ReadUInt32LittleEndian(buf[4..]) };
        uint keyTable = BinaryPrimitives.ReadUInt32LittleEndian(buf[8..]);
        uint dataTable = BinaryPrimitives.ReadUInt32LittleEndian(buf[12..]);
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(buf[16..]);
        if (count > 1024) throw new InvalidDataException("PARAM.SFO has an implausible entry count.");

        for (int i = 0; i < count; i++)
        {
            var e = buf.Slice(20 + i * 16, 16);
            ushort keyOff = BinaryPrimitives.ReadUInt16LittleEndian(e);
            var fmt = (SfoFormat)BinaryPrimitives.ReadUInt16LittleEndian(e[2..]);
            int len = (int)BinaryPrimitives.ReadUInt32LittleEndian(e[4..]);
            int max = (int)BinaryPrimitives.ReadUInt32LittleEndian(e[8..]);
            int dataOff = (int)BinaryPrimitives.ReadUInt32LittleEndian(e[12..]);

            var keySpan = buf[(int)(keyTable + keyOff)..];
            int z = keySpan.IndexOf((byte)0);
            string key = Encoding.ASCII.GetString(z >= 0 ? keySpan[..z] : keySpan);

            sfo.Entries.Add(new SfoEntry
            {
                Key = key,
                Format = fmt,
                Data = buf.Slice((int)dataTable + dataOff, len).ToArray(),
                MaxLength = max,
            });
        }
        return sfo;
    }

    public void SetString(string key, string value, int? maxLength = null)
    {
        var bytes = Encoding.UTF8.GetBytes(value + "\0");
        var entry = this[key];
        if (entry == null)
        {
            entry = new SfoEntry { Key = key, Format = SfoFormat.Utf8 };
            Entries.Add(entry);
        }
        entry.Format = SfoFormat.Utf8;
        entry.Data = bytes;
        int required = (bytes.Length + 3) & ~3;
        entry.MaxLength = Math.Max(maxLength ?? entry.MaxLength, required);
    }

    public void SetInt(string key, int value)
    {
        var entry = this[key];
        if (entry == null)
        {
            entry = new SfoEntry { Key = key };
            Entries.Add(entry);
        }
        entry.Format = SfoFormat.Int32;
        entry.Data = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(entry.Data, value);
        entry.MaxLength = 4;
    }

    public byte[] ToArray()
    {
        var entries = Entries.OrderBy(e => e.Key, StringComparer.Ordinal).ToList();

        var keyTable = new MemoryStream();
        var keyOffsets = new List<int>();
        foreach (var e in entries)
        {
            keyOffsets.Add((int)keyTable.Length);
            var k = Encoding.ASCII.GetBytes(e.Key);
            keyTable.Write(k);
            keyTable.WriteByte(0);
        }
        while (keyTable.Length % 4 != 0) keyTable.WriteByte(0);

        var dataTable = new MemoryStream();
        var dataOffsets = new List<int>();
        foreach (var e in entries)
        {
            dataOffsets.Add((int)dataTable.Length);
            int max = Math.Max(e.MaxLength, e.Data.Length);
            dataTable.Write(e.Data);
            for (int i = e.Data.Length; i < max; i++) dataTable.WriteByte(0);
        }

        int keyStart = 20 + entries.Count * 16;
        int dataStart = keyStart + (int)keyTable.Length;
        var outBuf = new byte[dataStart + dataTable.Length];
        var s = outBuf.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(s, Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(s[4..], Version);
        BinaryPrimitives.WriteUInt32LittleEndian(s[8..], (uint)keyStart);
        BinaryPrimitives.WriteUInt32LittleEndian(s[12..], (uint)dataStart);
        BinaryPrimitives.WriteUInt32LittleEndian(s[16..], (uint)entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            var idx = s.Slice(20 + i * 16, 16);
            BinaryPrimitives.WriteUInt16LittleEndian(idx, (ushort)keyOffsets[i]);
            BinaryPrimitives.WriteUInt16LittleEndian(idx[2..], (ushort)e.Format);
            BinaryPrimitives.WriteUInt32LittleEndian(idx[4..], (uint)e.Data.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(idx[8..], (uint)Math.Max(e.MaxLength, e.Data.Length));
            BinaryPrimitives.WriteUInt32LittleEndian(idx[12..], (uint)dataOffsets[i]);
        }
        keyTable.ToArray().CopyTo(s[keyStart..]);
        dataTable.ToArray().CopyTo(s[dataStart..]);
        return outBuf;
    }
}
