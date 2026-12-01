using PS3DiscToPkg.Core;
using Xunit;

namespace PS3DiscToPkg.Tests;

public class SplitTests : IDisposable
{
    private const long MiB = 1024 * 1024;
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("split_");
    public void Dispose() => _dir.Delete(true);
    private string P(string name) => Path.Combine(_dir.FullName, name);

    private static byte[] Data(int size) { var b = new byte[size]; new Random(size).NextBytes(b); return b; }

    [Fact]
    public void SplitsAtPartSize_AndJoinsBack()
    {
        var data = Data((int)(2 * MiB + 12345));
        using (var s = new SplitFileStream(P("g.pkg"), MiB))
        {
            for (int i = 0; i < data.Length; i += 77777) s.Write(data, i, Math.Min(77777, data.Length - i));
            var files = s.Commit();
            Assert.Equal(new[] { "g.pkg.66600", "g.pkg.66601", "g.pkg.66602" }, files.Select(Path.GetFileName));
        }
        Assert.Equal(MiB, new FileInfo(P("g.pkg.66600")).Length);
        Assert.Equal(12345, new FileInfo(P("g.pkg.66602")).Length);
        var joined = new[] { "g.pkg.66600", "g.pkg.66601", "g.pkg.66602" }.SelectMany(f => File.ReadAllBytes(P(f))).ToArray();
        Assert.Equal(data, joined);
        Assert.False(File.Exists(P("g.pkg")));
        Assert.Empty(Directory.GetFiles(_dir.FullName, "*.tmp"));
    }

    [Fact]
    public void ExactlyOnePart_IsAPlainPkg()
    {
        using var s = new SplitFileStream(P("g.pkg"), MiB);
        s.Write(Data((int)MiB));
        Assert.Equal(new[] { P("g.pkg") }, s.Commit());
        Assert.False(File.Exists(P("g.pkg.66600")));
    }

    [Fact]
    public void NotCommitted_LeavesNothingBehind()
    {
        using (var s = new SplitFileStream(P("g.pkg"), MiB)) s.Write(Data((int)(3 * MiB)));
        Assert.Empty(Directory.GetFiles(_dir.FullName));
    }

    [Fact]
    public void Commit_RemovesStalePartsFromEarlierRun()
    {
        for (int i = 0; i < 5; i++) File.WriteAllText(SplitFileStream.PartName(P("g.pkg"), i), "old");
        using var s = new SplitFileStream(P("g.pkg"), MiB);
        s.Write(Data((int)(MiB + 1)));
        s.Commit();
        Assert.Equal(2, Directory.GetFiles(_dir.FullName, "g.pkg.666*").Length);
    }

    [Fact]
    public void DefaultPartSize_FitsFat32() =>
        Assert.True(SplitFileStream.DefaultPartSize < uint.MaxValue);

    [Fact]
    public void JoinScript_EscapesPercent()
    {
        var bat = SplitFileStream.JoinScript(new[] { "100% Game.pkg.66600", "100% Game.pkg.66601" }, "100% Game.pkg");
        Assert.Contains("copy /b \"100%% Game.pkg.66600\" + \"100%% Game.pkg.66601\" \"100%% Game.pkg\"", bat);
        Assert.Contains("\r\n", bat);
    }
}
