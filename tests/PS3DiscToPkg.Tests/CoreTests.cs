using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using PS3DiscToPkg.Core;
using PS3DiscToPkg.Core.Sources;
using Xunit;

namespace PS3DiscToPkg.Tests;

public class CoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "p2p_test_" + Guid.NewGuid().ToString("N"));

    public CoreTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static byte[] MakeSfo(string category = "DG")
    {
        var sfo = new SfoFile();
        sfo.SetString("TITLE", "Test Game", 128);
        sfo.SetString("TITLE_ID", "BLUS12345", 16);
        sfo.SetString("CATEGORY", category, 4);
        sfo.SetString("APP_VER", "01.00", 8);
        sfo.SetInt("BOOTABLE", 1);
        return sfo.ToArray();
    }

    private string MakeDisc(byte[]? eboot = null)
    {
        var root = Path.Combine(_dir, "disc");
        Directory.CreateDirectory(Path.Combine(root, "PS3_GAME", "USRDIR", "sub"));
        File.WriteAllBytes(Path.Combine(root, "PS3_DISC.SFB"), new byte[0x300]);
        File.WriteAllBytes(Path.Combine(root, "PS3_GAME", "PARAM.SFO"), MakeSfo());
        eboot ??= Encoding.ASCII.GetBytes("SCE\0").Concat(new byte[1000]).ToArray();
        File.WriteAllBytes(Path.Combine(root, "PS3_GAME", "USRDIR", "EBOOT.BIN"), eboot);
        var rnd = new Random(1);
        foreach (var size in new[] { 0, 1, 15, 16, 17, 100_003 })
        {
            var b = new byte[size]; rnd.NextBytes(b);
            File.WriteAllBytes(Path.Combine(root, "PS3_GAME", "USRDIR", "sub", $"f{size}.bin"), b);
        }
        return root;
    }

    [Fact]
    public void Sfo_RoundTrips()
    {
        var sfo = SfoFile.Parse(MakeSfo());
        Assert.Equal("BLUS12345", sfo.GetString("TITLE_ID"));
        Assert.Equal("1", sfo.GetString("BOOTABLE"));
        sfo.SetString("CATEGORY", "HG");
        var again = SfoFile.Parse(sfo.ToArray());
        Assert.Equal("HG", again.GetString("CATEGORY"));
        Assert.Equal("Test Game", again.GetString("TITLE"));
        Assert.Equal(128, again["TITLE"]!.MaxLength);
    }

    [Fact]
    public void Sfo_RejectsGarbage() => Assert.Throws<InvalidDataException>(() => SfoFile.Parse(new byte[64]));

    [Fact]
    public void Keystream_MatchesReferenceSha1()
    {
        var key = Enumerable.Range(1, 16).Select(i => (byte)(i * 7)).ToArray();
        var data = new byte[16 * 5000];
        PkgBuilder.CryptInPlace(key, data, data.Length, 123);
        for (int b = 0; b < 5000; b += 499)
        {
            var ctx = new byte[64];
            Array.Copy(key, 0, ctx, 0, 8); Array.Copy(key, 0, ctx, 8, 8);
            Array.Copy(key, 8, ctx, 16, 8); Array.Copy(key, 8, ctx, 24, 8);
            BinaryPrimitives.WriteUInt64BigEndian(ctx.AsSpan(56), 123UL + (ulong)b);
            var expect = SHA1.HashData(ctx).AsSpan(0, 16).ToArray();
            Assert.Equal(expect, data.AsSpan(b * 16, 16).ToArray());
        }
    }

    [Fact]
    public void Convert_ProducesDecryptablePackage()
    {
        var root = MakeDisc();
        var pkgPath = Path.Combine(_dir, "out.pkg");
        using (var src = GameSource.Open(root))
            DiscConverter.Convert(src, pkgPath, new ConvertOptions());

        var pkg = File.ReadAllBytes(pkgPath);
        Assert.Equal(0x7F504B47u, BinaryPrimitives.ReadUInt32BigEndian(pkg));
        Assert.Equal((ulong)pkg.Length, BinaryPrimitives.ReadUInt64BigEndian(pkg.AsSpan(0x18)));
        string cid = Encoding.ASCII.GetString(pkg, 0x30, 36);
        Assert.Equal("UP0001-HDUS12345_00-TESTGAME00000000", cid); // own install folder, not the disc's game-data folder

        uint count = BinaryPrimitives.ReadUInt32BigEndian(pkg.AsSpan(0x14));
        ulong dataOff = BinaryPrimitives.ReadUInt64BigEndian(pkg.AsSpan(0x20));
        ulong dataSize = BinaryPrimitives.ReadUInt64BigEndian(pkg.AsSpan(0x28));
        var qa = pkg.AsSpan(0x60, 16).ToArray();
        var plain = PkgBuilder.Crypt(qa, pkg, (int)dataOff, (int)dataSize, 0);

        var files = new Dictionary<string, byte[]>();
        for (int i = 0; i < count; i++)
        {
            var e = plain.AsSpan(i * 0x20, 0x20);
            int nOff = (int)BinaryPrimitives.ReadUInt32BigEndian(e), nLen = (int)BinaryPrimitives.ReadUInt32BigEndian(e[4..]);
            int fOff = (int)BinaryPrimitives.ReadUInt64BigEndian(e[8..]), fLen = (int)BinaryPrimitives.ReadUInt64BigEndian(e[16..]);
            uint flags = BinaryPrimitives.ReadUInt32BigEndian(e[24..]);
            var name = Encoding.UTF8.GetString(plain, nOff, nLen);
            if ((flags & 0xFF) != 4) files[name] = plain.AsSpan(fOff, fLen).ToArray();
        }
        var sfo = SfoFile.Parse(files["PARAM.SFO"]);
        Assert.Equal("HG", sfo.GetString("CATEGORY"));
        Assert.Equal("HDUS12345", sfo.GetString("TITLE_ID"));   // must match the install folder
        foreach (var f in Directory.GetFiles(Path.Combine(root, "PS3_GAME", "USRDIR"), "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(Path.Combine(root, "PS3_GAME"), f).Replace('\\', '/');
            Assert.Equal(File.ReadAllBytes(f), files[rel]);
        }
    }

    [Fact]
    public void Inspect_DetectsEncryptedEboot()
    {
        var root = MakeDisc(eboot: new byte[512]);
        using var src = GameSource.Open(root);
        Assert.Throws<SourceEncryptedException>(() => DiscConverter.Inspect(src));
    }

    [Fact]
    public void NpdrmDetection()
    {
        var self = new byte[0x200];
        "SCE\0"u8.CopyTo(self);
        BinaryPrimitives.WriteUInt64BigEndian(self.AsSpan(0x28), 0x70);
        BinaryPrimitives.WriteUInt32BigEndian(self.AsSpan(0x7C), 8);
        Assert.True(DiscConverter.IsNpdrmSelf(self));
        BinaryPrimitives.WriteUInt32BigEndian(self.AsSpan(0x7C), 4);
        Assert.False(DiscConverter.IsNpdrmSelf(self));
    }

    [Theory]
    [InlineData("UP0001-BLUS12345_00-ABCDEFGHIJKLMNOP", true)]
    [InlineData("UP0001-BLUS1234_00-ABCDEFGHIJKLMNOP", false)]
    [InlineData("up0001-BLUS12345_00-ABCDEFGHIJKLMNOP", false)]
    public void ContentIdValidation(string id, bool ok) => Assert.Equal(ok, DiscConverter.IsValidContentId(id));

    [Theory]
    [InlineData("BLUS31156", "HDUS31156")]
    [InlineData("BLES01807", "HDES01807")]
    [InlineData("BLJM61019", "HDJM61019")]
    [InlineData("BCUS98174", "HDUS98174")]
    public void HddTitleId_NeverReusesTheDiscFolder(string disc, string hdd)
    {
        Assert.Equal(hdd, DiscConverter.HddTitleId(disc));
        Assert.NotEqual(disc, DiscConverter.HddTitleId(disc));
    }

    [Fact]
    public void SameFolderOption_KeepsDiscTitleId()
    {
        var root = MakeDisc();
        var pkgPath = Path.Combine(_dir, "same.pkg");
        using (var src = GameSource.Open(root))
            DiscConverter.Convert(src, pkgPath, new ConvertOptions { UseOwnInstallFolder = false });
        var pkg = File.ReadAllBytes(pkgPath);
        Assert.Equal("UP0001-BLUS12345_00-TESTGAME00000000", Encoding.ASCII.GetString(pkg, 0x30, 36));
    }
}
