using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PS3DiscToPkg.Core;

/// <summary>A 16 byte PS3 disc key plus where it came from.</summary>
public sealed record DiscKey(byte[] Key, string Source, string? TitleId = null)
{
    public string Hex => Convert.ToHexString(Key);
}

/// <summary>
/// Loads PS3 disc keys from the formats used by the PS3 preservation community:
/// <list type="bullet">
/// <item><c>.dkey</c> / <c>.key</c> / text: 32 hex characters (the disc key itself, as published by redump.org)</item>
/// <item><c>.ird</c>: "ISO Rebuild Data" files. They hold "data1", from which the disc key is derived.</item>
/// </list>
/// The program ships no keys; the user supplies the IRD/key for a disc they own.
/// </summary>
public static class DiscKeys
{
    // Public constants used to turn IRD "data1" into the disc key (AES-128-CBC encrypt).
    private static readonly byte[] D1Key = Convert.FromHexString("380BCF0B53455B3C7817AB4FA3BA90ED");
    private static readonly byte[] D1Iv = Convert.FromHexString("69474772AF6FDAB342743AA50CCA90E0");

    public static byte[] DeriveFromData1(byte[] data1)
    {
        using var aes = Aes.Create();
        aes.Key = D1Key;
        return aes.EncryptCbc(data1, D1Iv, PaddingMode.None);
    }

    /// <summary>Inverse of <see cref="DeriveFromData1"/> (used for tests / IRD creation).</summary>
    public static byte[] Data1FromKey(byte[] key)
    {
        using var aes = Aes.Create();
        aes.Key = D1Key;
        return aes.DecryptCbc(key, D1Iv, PaddingMode.None);
    }

    public static DiscKey FromHex(string text, string source = "manual entry")
    {
        var hex = Regex.Replace(text, @"\s|0x|-", "", RegexOptions.IgnoreCase);
        if (!Regex.IsMatch(hex, "^[0-9a-fA-F]{32}$"))
            throw new FormatException("A disc key must be exactly 32 hexadecimal characters.");
        return new DiscKey(Convert.FromHexString(hex), source);
    }

    /// <summary>Load a key from an .ird, .dkey, .key or text file.</summary>
    public static DiscKey FromFile(string path)
    {
        var bytes = File.ReadAllBytes(path);
        bool gzip = bytes.Length > 2 && bytes[0] == 0x1F && bytes[1] == 0x8B;
        bool ird = gzip || (bytes.Length > 4 && Encoding.ASCII.GetString(bytes, 0, 4) == "3IRD");
        if (ird)
        {
            var info = ParseIrd(bytes);
            return new DiscKey(DeriveFromData1(info.Data1), Path.GetFileName(path), info.TitleId);
        }
        var text = Encoding.ASCII.GetString(bytes).Trim();
        var m = Regex.Match(text, "[0-9a-fA-F]{32}");
        if (!m.Success) throw new FormatException($"{Path.GetFileName(path)} does not contain a disc key (32 hex characters).");
        return FromHex(m.Value, Path.GetFileName(path)) with { TitleId = TitleIdFromName(path) };
    }

    public sealed record IrdInfo(int Version, string TitleId, string Title, byte[] Data1, byte[] Data2);

    /// <summary>Parse an IRD file (versions 6-9), gzip compressed or not.</summary>
    public static IrdInfo ParseIrd(byte[] fileBytes)
    {
        byte[] raw = fileBytes;
        if (raw.Length > 2 && raw[0] == 0x1F && raw[1] == 0x8B)
        {
            using var gz = new GZipStream(new MemoryStream(raw), CompressionMode.Decompress);
            using var ms = new MemoryStream();
            gz.CopyTo(ms);
            raw = ms.ToArray();
        }
        using var r = new BinaryReader(new MemoryStream(raw), Encoding.UTF8);
        if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "3IRD") throw new InvalidDataException("Not an IRD file.");
        int version = r.ReadByte();
        if (version < 6 || version > 9) throw new InvalidDataException($"Unsupported IRD version {version}.");
        string titleId = Encoding.ASCII.GetString(r.ReadBytes(9));
        string title = r.ReadString();                 // 7-bit length prefixed UTF-8
        r.ReadBytes(4);                                // system version
        r.ReadBytes(5);                                // game version
        r.ReadBytes(5);                                // app version
        if (version == 7) r.ReadUInt32();              // id
        r.ReadBytes(r.ReadInt32());                    // compressed ISO header
        r.ReadBytes(r.ReadInt32());                    // compressed ISO footer
        int regions = r.ReadByte();
        r.ReadBytes(regions * 16);                     // region MD5s
        int files = r.ReadInt32();
        r.ReadBytes(files * (8 + 16));                 // file sector + MD5
        r.ReadUInt16();                                // extra config
        r.ReadUInt16();                                // attachments
        if (version >= 9) r.ReadBytes(0x73);           // PIC
        var data1 = r.ReadBytes(16);
        var data2 = r.ReadBytes(16);
        if (data1.Length != 16 || data2.Length != 16) throw new InvalidDataException("IRD file is truncated.");
        return new IrdInfo(version, titleId, title, data1, data2);
    }

    /// <summary>Build a minimal (uncompressed) IRD - used by the test-suite.</summary>
    public static byte[] BuildIrd(string titleId, string title, byte[] data1, int version = 9)
    {
        var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            w.Write("3IRD"u8.ToArray()); w.Write((byte)version);
            w.Write(Encoding.ASCII.GetBytes(titleId.PadRight(9)[..9]));
            w.Write(title);
            w.Write(Encoding.ASCII.GetBytes("4.21")); w.Write(Encoding.ASCII.GetBytes("01.00")); w.Write(Encoding.ASCII.GetBytes("01.00"));
            if (version == 7) w.Write(0u);
            w.Write(0); w.Write(0);   // header / footer
            w.Write((byte)0);         // regions
            w.Write(0);               // files
            w.Write((ushort)0); w.Write((ushort)0);
            if (version >= 9) w.Write(new byte[0x73]);
            w.Write(data1); w.Write(new byte[16]);
            if (version < 9) w.Write(new byte[0x73]);
            if (version > 7) w.Write(0u);
            w.Write(0u);              // crc (not checked)
        }
        return ms.ToArray();
    }

    private static string? TitleIdFromName(string path)
    {
        var m = Regex.Match(Path.GetFileName(path).ToUpperInvariant(), "([A-Z]{4})[-_ ]?([0-9]{5})");
        return m.Success ? m.Groups[1].Value + m.Groups[2].Value : null;
    }

    /// <summary>Folders searched automatically for keys: "keys" next to the exe and Documents\PS3 PKG\keys.</summary>
    public static IReadOnlyList<string> KeyFolders()
    {
        var list = new List<string> { Path.Combine(AppContext.BaseDirectory, "keys") };
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (!string.IsNullOrEmpty(docs)) list.Add(Path.Combine(docs, "PS3 PKG", "keys"));
        return list;
    }

    /// <summary>Every readable key in the key folders (used when the disc's title ID can't be read).</summary>
    public static IEnumerable<DiscKey> AllKeys(IEnumerable<string>? folders = null)
    {
        foreach (var dir in folders ?? KeyFolders())
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                if (Path.GetExtension(f).ToLowerInvariant() is not (".ird" or ".dkey" or ".key" or ".txt")) continue;
                DiscKey? k = null;
                try { k = FromFile(f); } catch { }
                if (k != null) yield return k;
            }
        }
    }

    /// <summary>Find a key file for <paramref name="titleId"/> (e.g. BLUS30443*.ird / *.dkey) in the key folders.</summary>
    public static DiscKey? FindForTitle(string titleId, IEnumerable<string>? folders = null)
    {
        foreach (var dir in folders ?? KeyFolders())
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                var ext = Path.GetExtension(f).ToLowerInvariant();
                if (ext is not (".ird" or ".dkey" or ".key" or ".txt")) continue;
                if (TitleIdFromName(f) != titleId) continue;
                try { return FromFile(f); } catch { /* unreadable, keep looking */ }
            }
        }
        return null;
    }
}
