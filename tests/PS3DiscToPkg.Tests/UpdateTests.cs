using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using PS3DiscToPkg.Core;
using PS3DiscToPkg.Core.Sources;
using Xunit;

namespace PS3DiscToPkg.Tests;

public class UpdateTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("upd_");
    public void Dispose() => _dir.Delete(true);
    private string P(params string[] parts) => Path.Combine(new[] { _dir.FullName }.Concat(parts).ToArray());

    private const string Xml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <titlepatch status="alive" titleid="BLUS30443">
          <tag name="BLUS30443_T5" popup="true" signoff="true">
            <package version="01.02" size="2000" sha1sum="bb" url="http://b0.ww.np.dl.playstation.net/tppkg/np/BLUS30443/x/UP9000-BLUS30443_00-A0102-V0100-PE.pkg" ps3_system_ver="03.5500"/>
            <package version="01.01" size="1000" sha1sum="aa" url="http://b0.ww.np.dl.playstation.net/tppkg/np/BLUS30443/x/UP9000-BLUS30443_00-A0101-V0100-PE.pkg" ps3_system_ver="04.8100">
              <paramsfo><TITLE>Some Game</TITLE></paramsfo>
            </package>
          </tag>
        </titlepatch>
        """;

    [Fact]
    public void VersionXml_IsParsedAndSorted()
    {
        var info = new UpdateInfo("BLUS30443", GameUpdates.ParseVersionXml(Xml));
        Assert.Equal(new[] { "01.01", "01.02" }, info.Packages.Select(p => p.Version));
        Assert.Equal("01.02", info.Latest!.Version);
        Assert.Equal(3000, info.TotalSize);
        Assert.Equal("04.8100", info.RequiredFirmware);
        Assert.Equal("UP9000-BLUS30443_00-A0101-V0100-PE.pkg", info.Packages[0].FileName);
        Assert.Empty(GameUpdates.ParseVersionXml(""));
    }

    [Theory]
    [InlineData("04.8100", "4.81")]
    [InlineData("03.5500", "3.55")]
    [InlineData(null, "?")]
    public void FirmwarePretty(string? raw, string expected) => Assert.Equal(expected, Firmware.Pretty(raw));

    [Fact]
    public void Sha1_AcceptsWholeFileOrBodyWithoutFooter()
    {
        var data = RandomNumberGenerator.GetBytes(5000);
        var f = P("x.pkg");
        File.WriteAllBytes(f, data);
        Assert.True(GameUpdates.Verify(f, Convert.ToHexString(SHA1.HashData(data))));
        Assert.True(GameUpdates.Verify(f, Convert.ToHexString(SHA1.HashData(data.AsSpan(0, data.Length - 0x20))).ToLowerInvariant()));
        Assert.False(GameUpdates.Verify(f, new string('0', 40)));
    }

    [Fact]
    public void RetailPkg_RoundTrips()
    {
        var big = RandomNumberGenerator.GetBytes(5_000_017);
        var f = P("u.pkg");
        RetailPkg.WriteTestPackage(f, "UP0001-BLUS30443_00-0000000000000000",
            new (string, byte[]?)[] { ("USRDIR", null), ("USRDIR/a.bin", Encoding.ASCII.GetBytes("hello")), ("USRDIR/big.dat", big) });
        using var pkg = new RetailPkg(f);
        Assert.Equal("UP0001-BLUS30443_00-0000000000000000", pkg.ContentId);
        Assert.True(pkg.Entries[0].IsDirectory);
        Assert.Equal("hello", Encoding.ASCII.GetString(pkg.Read(pkg.Entries[1].Offset, 5)));
        using var s = pkg.OpenEntry(pkg.Entries[2]);
        var ms = new MemoryStream();
        s.CopyTo(ms, 81_920);
        Assert.Equal(big, ms.ToArray());
    }

    [Fact]
    public void Convert_MergesUpdatesOverDiscFiles()
    {
        // disc
        var disc = P("disc");
        Directory.CreateDirectory(Path.Combine(disc, "PS3_GAME", "USRDIR"));
        var sfo = new SfoFile();
        sfo.SetString("TITLE", "Test", 128); sfo.SetString("TITLE_ID", "BLUS30443", 16);
        sfo.SetString("CATEGORY", "DG", 4); sfo.SetString("APP_VER", "01.00", 8); sfo.SetString("PS3_SYSTEM_VER", "03.0000", 8);
        File.WriteAllBytes(Path.Combine(disc, "PS3_GAME", "PARAM.SFO"), sfo.ToArray());
        File.WriteAllBytes(Path.Combine(disc, "PS3_GAME", "USRDIR", "EBOOT.BIN"), "SCE\0"u8.ToArray().Concat(new byte[600]).ToArray());
        File.WriteAllText(Path.Combine(disc, "PS3_GAME", "USRDIR", "keep.txt"), "from disc");
        File.WriteAllText(Path.Combine(disc, "PS3_GAME", "USRDIR", "patched.txt"), "old");

        // two updates
        SfoFile UpdSfo(string ver, string sys)
        {
            var u = new SfoFile();
            u.SetString("APP_VER", ver, 8); u.SetString("CATEGORY", "GD", 4); u.SetString("PS3_SYSTEM_VER", sys, 8);
            return u;
        }
        var npdrm = new byte[0x400];
        "SCE\0"u8.CopyTo(npdrm);
        BinaryPrimitives.WriteUInt64BigEndian(npdrm.AsSpan(0x28), 0x70);
        BinaryPrimitives.WriteUInt32BigEndian(npdrm.AsSpan(0x7C), 8);
        var u1 = P("u1.pkg"); var u2 = P("u2.pkg");
        RetailPkg.WriteTestPackage(u1, "UP0001-BLUS30443_00-0000000000000000", new (string, byte[]?)[]
        {
            ("PARAM.SFO", UpdSfo("01.01", "03.5500").ToArray()),
            ("USRDIR/EBOOT.BIN", npdrm),
            ("USRDIR/patched.txt", "v1.01"u8.ToArray()),
        });
        RetailPkg.WriteTestPackage(u2, "UP0001-BLUS30443_00-0000000000000000", new (string, byte[]?)[]
        {
            ("PARAM.SFO", UpdSfo("01.03", "04.2100").ToArray()),
            ("USRDIR/patched.txt", "v1.03"u8.ToArray()),
            ("USRDIR/new/deep/file.dat", "new"u8.ToArray()),
        });

        var outPkg = P("out.pkg");
        using (var src = GameSource.Open(disc))
            DiscConverter.Convert(src, outPkg, new ConvertOptions { UpdatePackages = new[] { u1, u2 } });

        var files = DebugPkg.Extract(outPkg, out var dirs, out var types);
        Assert.Equal("from disc", Encoding.ASCII.GetString(files["USRDIR/keep.txt"]));
        Assert.Equal("v1.03", Encoding.ASCII.GetString(files["USRDIR/patched.txt"]));
        Assert.Equal("new", Encoding.ASCII.GetString(files["USRDIR/new/deep/file.dat"]));
        Assert.Equal(npdrm, files["USRDIR/EBOOT.BIN"]);
        Assert.Equal(PkgItem.TypeNpdrmSelf, types["USRDIR/EBOOT.BIN"]);
        Assert.Contains("USRDIR/new", dirs);
        Assert.Contains("USRDIR/new/deep", dirs);
        Assert.True(dirs.IndexOf("USRDIR/new") < dirs.IndexOf("USRDIR/new/deep"));
        var outSfo = SfoFile.Parse(files["PARAM.SFO"]);
        Assert.Equal("01.03", outSfo.GetString("APP_VER"));
        Assert.Equal("04.2100", outSfo.GetString("PS3_SYSTEM_VER"));
        Assert.Equal("HG", outSfo.GetString("CATEGORY"));
    }
}

/// <summary>Minimal debug-PKG extractor for tests.</summary>
internal static class DebugPkg
{
    public static Dictionary<string, byte[]> Extract(string path, out List<string> dirs, out Dictionary<string, uint> types)
    {
        var pkg = File.ReadAllBytes(path);
        uint count = BinaryPrimitives.ReadUInt32BigEndian(pkg.AsSpan(0x14));
        int dataOff = (int)BinaryPrimitives.ReadUInt64BigEndian(pkg.AsSpan(0x20));
        int dataSize = (int)BinaryPrimitives.ReadUInt64BigEndian(pkg.AsSpan(0x28));
        var plain = PkgBuilder.Crypt(pkg.AsSpan(0x60, 16).ToArray(), pkg, dataOff, dataSize, 0);
        var files = new Dictionary<string, byte[]>();
        dirs = new List<string>();
        types = new Dictionary<string, uint>();
        for (int i = 0; i < count; i++)
        {
            var e = plain.AsSpan(i * 0x20, 0x20);
            var name = Encoding.UTF8.GetString(plain, (int)BinaryPrimitives.ReadUInt32BigEndian(e), (int)BinaryPrimitives.ReadUInt32BigEndian(e[4..]));
            int off = (int)BinaryPrimitives.ReadUInt64BigEndian(e[8..]), len = (int)BinaryPrimitives.ReadUInt64BigEndian(e[16..]);
            uint type = BinaryPrimitives.ReadUInt32BigEndian(e[24..]) & 0xFF;
            if (type == PkgItem.TypeDirectory) dirs.Add(name);
            else { files[name] = plain.AsSpan(off, len).ToArray(); types[name] = type; }
        }
        return files;
    }
}
