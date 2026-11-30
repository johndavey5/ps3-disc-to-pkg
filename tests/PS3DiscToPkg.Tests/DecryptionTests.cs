using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using PS3DiscToPkg.Core;
using PS3DiscToPkg.Core.Sources;
using Xunit;

namespace PS3DiscToPkg.Tests;

public class DecryptionTests
{
    private const int S = 2048;

    private sealed class MemorySectors(byte[] data) : ISectorReader
    {
        public string Description => "memory";
        public void Read(long sector, Span<byte> buffer) => data.AsSpan((int)(sector * S), buffer.Length).CopyTo(buffer);
        public void Dispose() { }
    }

    private static byte[] Encrypt(byte[] key, long sector, byte[] plain)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        var iv = new byte[16];
        BinaryPrimitives.WriteUInt32BigEndian(iv.AsSpan(12), (uint)sector);
        return aes.EncryptCbc(plain, iv, PaddingMode.None);
    }

    [Fact]
    public void RegionMap_GapsAreEncryptedRegions()
    {
        var sec0 = new byte[S];
        BinaryPrimitives.WriteUInt32BigEndian(sec0, 3);
        uint[] pairs = { 0, 9, 20, 29, 40, 49 };
        for (int i = 0; i < pairs.Length; i++) BinaryPrimitives.WriteUInt32BigEndian(sec0.AsSpan(8 + i * 4), pairs[i]);
        var regions = DecryptingSectorReader.ParseRegionMap(sec0);
        Assert.Equal(new (long, long)[] { (10, 20), (30, 40) }, regions);
    }

    [Fact]
    public void Decryptor_RestoresEncryptedSectorsOnly()
    {
        var key = RandomNumberGenerator.GetBytes(16);
        const int sectors = 12;
        var plain = RandomNumberGenerator.GetBytes(sectors * S);
        plain.AsSpan(0, S).Clear();
        BinaryPrimitives.WriteUInt32BigEndian(plain, 2);                  // 2 plain regions
        BinaryPrimitives.WriteUInt32BigEndian(plain.AsSpan(8), 0);        // [0,3]
        BinaryPrimitives.WriteUInt32BigEndian(plain.AsSpan(12), 3);
        BinaryPrimitives.WriteUInt32BigEndian(plain.AsSpan(16), 10);      // [10,11]
        BinaryPrimitives.WriteUInt32BigEndian(plain.AsSpan(20), 11);
        plain.AsSpan(6 * S, S).Clear();                                   // a zero sector inside the encrypted area

        var disc = (byte[])plain.Clone();
        for (int s = 4; s < 10; s++)
            Encrypt(key, s, plain.AsSpan(s * S, S).ToArray()).CopyTo(disc, s * S);

        using var dec = new DecryptingSectorReader(new MemorySectors(disc), key);
        var outBuf = new byte[sectors * S];
        dec.Read(0, outBuf);
        Assert.Equal(plain, outBuf);

        // unaligned partial read
        var part = new byte[3 * S];
        dec.Read(5, part);
        Assert.Equal(plain.AsSpan(5 * S, 3 * S).ToArray(), part);
    }

    [Theory]
    [InlineData(9)]
    [InlineData(8)]
    [InlineData(7)]
    [InlineData(6)]
    public void Ird_RoundTripsAndDerivesKey(int version)
    {
        var key = RandomNumberGenerator.GetBytes(16);
        var data1 = DiscKeys.Data1FromKey(key);
        Assert.Equal(key, DiscKeys.DeriveFromData1(data1));

        var ird = DiscKeys.BuildIrd("BLUS30443", "Some Game", data1, version);
        var info = DiscKeys.ParseIrd(ird);
        Assert.Equal("BLUS30443", info.TitleId);
        Assert.Equal("Some Game", info.Title);
        Assert.Equal(data1, info.Data1);

        // gzip-compressed, loaded from a file
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "BLUS30443.ird");
            using (var fs = File.Create(path))
            using (var gz = new GZipStream(fs, CompressionLevel.Optimal))
                gz.Write(ird);
            var k = DiscKeys.FromFile(path);
            Assert.Equal(key, k.Key);
            Assert.Equal("BLUS30443", k.TitleId);
            Assert.Equal(key, DiscKeys.FindForTitle("BLUS30443", new[] { dir.FullName })!.Key);
            Assert.Null(DiscKeys.FindForTitle("BLES00001", new[] { dir.FullName }));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void DkeyAndHexParsing()
    {
        var k = DiscKeys.FromHex("00 11 22 33 44 55 66 77 88 99 aa bb cc dd ee ff");
        Assert.Equal("00112233445566778899AABBCCDDEEFF", k.Hex);
        Assert.Throws<FormatException>(() => DiscKeys.FromHex("1234"));
    }

    [Fact]
    public void CoverArt_TriesRegionalFoldersInOrder()
    {
        var urls = CoverArt.CandidateUrls("BLES00932").ToList();
        Assert.StartsWith(CoverArt.BaseUrl + "/coverHQ/EN/BLES00932.jpg", urls[0]);
        Assert.Contains(urls, u => u.EndsWith("/cover/FR/BLES00932.jpg"));
        Assert.Equal("US", CoverArt.RegionsFor("BLUS30443")[0]);
        Assert.Equal("JA", CoverArt.RegionsFor("BLJM60001")[0]);
    }
}
