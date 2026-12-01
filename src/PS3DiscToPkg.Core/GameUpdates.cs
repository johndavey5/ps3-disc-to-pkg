using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PS3DiscToPkg.Core;

/// <summary>One official update package listed by Sony's update server.</summary>
public sealed record UpdatePackage(string Version, long Size, string? Sha1, string Url, string? SystemVersion)
{
    public string FileName => Path.GetFileName(new Uri(Url).AbsolutePath);
}

public sealed record UpdateInfo(string TitleId, IReadOnlyList<UpdatePackage> Packages)
{
    public UpdatePackage? Latest => Packages.Count > 0 ? Packages[^1] : null;
    public long TotalSize => Packages.Sum(p => p.Size);
    /// <summary>Highest firmware any of the updates needs, e.g. "04.81".</summary>
    public string? RequiredFirmware => Packages.Select(p => p.SystemVersion).Where(v => !string.IsNullOrEmpty(v)).Max(StringComparer.Ordinal);
}

public static class Firmware
{
    /// <summary>"04.2100" -> "4.21", "03.5500" -> "3.55".</summary>
    public static string Pretty(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return "?";
        var parts = v.Split('.');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var major)) return v;
        var minor = parts[1].Length >= 2 ? parts[1][..2] : parts[1];
        return $"{major}.{minor}";
    }
}

public sealed record DownloadProgress(int Index, int Count, long BytesDone, long BytesTotal, string FileName);

/// <summary>
/// Finds and downloads official PS3 game updates.
/// The list comes from <c>https://a0.ww.np.dl.playstation.net/tpl/np/&lt;ID&gt;/&lt;ID&gt;-ver.xml</c>
/// (the same list the console uses); packages are downloaded from Sony's CDN and checked
/// against the SHA-1 in that list. Only the title ID is sent.
/// </summary>
public static class GameUpdates
{
    /// <summary>Override with PS3D2P_UPDATE_BASE (used by tests).</summary>
    public static string BaseUrl { get; set; } =
        Environment.GetEnvironmentVariable("PS3D2P_UPDATE_BASE") ?? "https://a0.ww.np.dl.playstation.net/tpl/np";

    private const string SonyUpdateHost = "a0.ww.np.dl.playstation.net";

    public static string CacheFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) is { Length: > 0 } d ? d : Path.GetTempPath(),
        "PS3DiscToPkg", "updates");

    private static readonly Lazy<HttpClient> Http = new(() =>
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            SslOptions = new SslClientAuthenticationOptions
            {
                // Sony's PS3 update host uses a certificate from Sony's own root CA, which
                // Windows doesn't trust. Accept an untrusted *chain* for that one host only
                // (name mismatches are still rejected); every package is SHA-1 checked anyway.
                RemoteCertificateValidationCallback = (sender, cert, chain, errors) =>
                    errors == SslPolicyErrors.None ||
                    (errors == SslPolicyErrors.RemoteCertificateChainErrors && sender is SslStream s &&
                     string.Equals(s.TargetHostName, SonyUpdateHost, StringComparison.OrdinalIgnoreCase)),
            },
        };
        var c = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("PS3DiscToPkg/1.3 (+https://github.com/johndavey5/ps3-disc-to-pkg)");
        return c;
    });

    /// <summary>Ask Sony's server which updates exist. Returns an empty list when the game has none.</summary>
    public static async Task<UpdateInfo> CheckAsync(string titleId, CancellationToken ct = default)
    {
        if (!Regex.IsMatch(titleId, "^[A-Z]{4}[0-9]{5}$")) throw new ArgumentException("Invalid title ID.", nameof(titleId));
        var url = $"{BaseUrl.TrimEnd('/')}/{titleId}/{titleId}-ver.xml";
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        HttpResponseMessage resp;
        try { resp = await Http.Value.GetAsync(url, cts.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException("The PlayStation update server did not answer in time.");
        }
        catch (HttpRequestException ex)
        {
            throw new IOException($"Could not reach the PlayStation update server ({ex.Message}).", ex);
        }
        using (resp)
        {
            if (resp.StatusCode == HttpStatusCode.NotFound) return new UpdateInfo(titleId, Array.Empty<UpdatePackage>());
            resp.EnsureSuccessStatusCode();
            var xml = await resp.Content.ReadAsStringAsync(cts.Token);
            return new UpdateInfo(titleId, ParseVersionXml(xml));
        }
    }

    /// <summary>Parse a <c>-ver.xml</c> document: titlepatch/tag/package[@version,@size,@sha1sum,@url,@ps3_system_ver].</summary>
    public static IReadOnlyList<UpdatePackage> ParseVersionXml(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return Array.Empty<UpdatePackage>();
        var doc = XDocument.Parse(xml);
        return doc.Descendants("package")
            .Select(p => new UpdatePackage(
                (string?)p.Attribute("version") ?? "",
                long.TryParse((string?)p.Attribute("size"), out var size) ? size : 0,
                (string?)p.Attribute("sha1sum"),
                (string?)p.Attribute("url") ?? "",
                (string?)p.Attribute("ps3_system_ver")))
            .Where(p => Uri.TryCreate(p.Url, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https"))
            .GroupBy(p => p.Version).Select(g => g.Last())
            .OrderBy(p => p.Version, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Download every package (or reuse the cache), verifying sizes and SHA-1. Returns local paths in install order.</summary>
    public static async Task<IReadOnlyList<string>> DownloadAsync(UpdateInfo info, IProgress<DownloadProgress>? progress = null,
        Action<string>? log = null, CancellationToken ct = default)
    {
        var dir = Path.Combine(CacheFolder, info.TitleId);
        Directory.CreateDirectory(dir);
        var paths = new List<string>();
        for (int i = 0; i < info.Packages.Count; i++)
        {
            var pkg = info.Packages[i];
            var dest = Path.Combine(dir, pkg.FileName);
            if (File.Exists(dest) && (pkg.Size == 0 || new FileInfo(dest).Length == pkg.Size) && Verify(dest, pkg.Sha1))
            {
                log?.Invoke($"Update {pkg.Version}: using cached {pkg.FileName}");
                progress?.Report(new DownloadProgress(i, info.Packages.Count, pkg.Size, pkg.Size, pkg.FileName));
                paths.Add(dest);
                continue;
            }
            log?.Invoke($"Downloading update {pkg.Version} ({Format.Bytes(pkg.Size)})...");
            var tmp = dest + ".download";
            try
            {
                using (var resp = await Http.Value.GetAsync(pkg.Url, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    resp.EnsureSuccessStatusCode();
                    long total = resp.Content.Headers.ContentLength ?? pkg.Size;
                    await using var src = await resp.Content.ReadAsStreamAsync(ct);
                    await using var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
                    var buf = new byte[1 << 20];
                    long done = 0;
                    int n;
                    while ((n = await src.ReadAsync(buf, ct)) > 0)
                    {
                        await dst.WriteAsync(buf.AsMemory(0, n), ct);
                        done += n;
                        progress?.Report(new DownloadProgress(i, info.Packages.Count, done, total, pkg.FileName));
                    }
                }
                if (pkg.Size > 0 && new FileInfo(tmp).Length != pkg.Size)
                    throw new IOException($"Update {pkg.Version} download is incomplete. Try again.");
                if (!Verify(tmp, pkg.Sha1))
                    throw new IOException($"Update {pkg.Version} failed its SHA-1 check (damaged download). Try again.");
                File.Move(tmp, dest, overwrite: true);
            }
            catch
            {
                try { File.Delete(tmp); } catch { }
                throw;
            }
            paths.Add(dest);
        }
        return paths;
    }

    /// <summary>
    /// The SHA-1 in the update list matches either the whole file or the file without its
    /// 0x20 byte footer (which itself stores that hash), so accept either.
    /// </summary>
    public static bool Verify(string file, string? sha1Hex)
    {
        if (string.IsNullOrWhiteSpace(sha1Hex)) return true;
        var expected = sha1Hex.Trim().ToUpperInvariant();
        using var fs = File.OpenRead(file);
        long len = fs.Length;
        using var whole = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        using var body = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        var buf = new byte[1 << 20];
        long pos = 0;
        int n;
        while ((n = fs.Read(buf)) > 0)
        {
            whole.AppendData(buf, 0, n);
            long bodyEnd = Math.Max(0, len - 0x20);
            int bodyPart = (int)Math.Clamp(bodyEnd - pos, 0, n);
            if (bodyPart > 0) body.AppendData(buf, 0, bodyPart);
            pos += n;
        }
        return Convert.ToHexString(whole.GetHashAndReset()) == expected
            || Convert.ToHexString(body.GetHashAndReset()) == expected;
    }
}
