using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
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
    /// <summary>What the server actually answered, for the log (e.g. "HTTPS 200, 3.1 KB, 21 updates listed").</summary>
    public string ServerAnswer { get; init; } = "";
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


    public static string CacheFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) is { Length: > 0 } d ? d : Path.GetTempPath(),
        "PS3DiscToPkg", "updates");

    private static readonly Lazy<HttpClient> Http = new(() =>
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ServerCertificateCustomValidationCallback = ValidateCertificate,
#pragma warning disable SYSLIB0039 // Sony's PS3 servers are old; allow TLS 1.0/1.1 if the OS still permits them.
            SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 | SslProtocols.Tls11 | SslProtocols.Tls,
#pragma warning restore SYSLIB0039
        };
        var c = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("PS3DiscToPkg/1.3 (+https://github.com/johndavey5/ps3-disc-to-pkg)");
        return c;
    });

    /// <summary>
    /// Sony's PS3 servers (a0.ww.np.dl.playstation.net) use certificates issued by Sony's private
    /// "SCEI DNAS Root" CA, which Windows doesn't trust, and whose names don't always match the host.
    /// Like the RPCS3 tools, accept a Sony-issued certificate for *.playstation.net hosts; everything
    /// else gets normal validation. Update packages are additionally checked by SHA-1.
    /// </summary>
    public static bool ValidateCertificate(HttpRequestMessage request, X509Certificate2? cert, X509Chain? chain, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None) return true;
        if (cert == null || errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable)) return false;
        var host = request.RequestUri?.Host ?? "";
        bool sonyHost = host.Equals("playstation.net", StringComparison.OrdinalIgnoreCase)
                        || host.EndsWith(".playstation.net", StringComparison.OrdinalIgnoreCase);
        var issuer = cert.GetNameInfo(X509NameType.SimpleName, forIssuer: true) ?? "";
        return sonyHost && issuer.StartsWith("SCEI DNAS Root", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The innermost, most useful message of an exception chain.</summary>
    public static string Describe(Exception ex)
    {
        var parts = new List<string>();
        for (var e = ex; e != null; e = e.InnerException)
            if (!parts.Contains(e.Message)) parts.Add(e.Message.TrimEnd('.'));
        return string.Join(" → ", parts);
    }

    /// <summary>Ask Sony's server which updates exist. Returns an empty list when the game has none.</summary>
    public static async Task<UpdateInfo> CheckAsync(string titleId, CancellationToken ct = default)
    {
        if (!Regex.IsMatch(titleId, "^[A-Z]{4}[0-9]{5}$")) throw new ArgumentException("Invalid title ID.", nameof(titleId));
        var url = $"{BaseUrl.TrimEnd('/')}/{titleId}/{titleId}-ver.xml";

        var first = await AskAsync(url, isFallback: false, ct);
        if (first.Info != null) return first.Info with { TitleId = titleId };

        // HTTPS didn't give a usable answer. Some networks / Windows setups can't complete TLS with
        // Sony's old servers, so try plain HTTP - but only trust it if it returns a real update list.
        if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            var second = await AskAsync("http://" + url["https://".Length..], isFallback: true, ct);
            if (second.Info != null) return second.Info with { TitleId = titleId };
            throw new IOException($"{first.Error} (plain HTTP retry: {second.Error})");
        }
        throw new IOException(first.Error);
    }

    private sealed record Answer(UpdateInfo? Info, string? Error);

    /// <summary>
    /// One request. Returns an <see cref="UpdateInfo"/> only for a definite answer:
    /// a 404 or empty body over HTTPS (= no updates), or a real &lt;titlepatch&gt; list.
    /// Anything else (connection errors, other status codes, HTML pages) is an error.
    /// </summary>
    private static async Task<Answer> AskAsync(string url, bool isFallback, CancellationToken ct)
    {
        string scheme = url.StartsWith("https", StringComparison.OrdinalIgnoreCase) ? "HTTPS" : "HTTP";
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        HttpResponseMessage resp;
        try { resp = await Http.Value.GetAsync(url, cts.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new Answer(null, "The PlayStation update server did not answer in time");
        }
        catch (HttpRequestException ex)
        {
            return new Answer(null, $"Could not connect to the PlayStation update server: {Describe(ex)}");
        }
        using (resp)
        {
            int code = (int)resp.StatusCode;
            if (resp.StatusCode == HttpStatusCode.NotFound && !isFallback)
                return new Answer(new UpdateInfo("", Array.Empty<UpdatePackage>()) { ServerAnswer = $"{scheme} 404 (no update list for this game)" }, null);
            if (!resp.IsSuccessStatusCode)
                return new Answer(null, $"The PlayStation update server answered {scheme} {code} {resp.ReasonPhrase}");

            var body = await resp.Content.ReadAsStringAsync(cts.Token);
            var size = Format.Bytes(System.Text.Encoding.UTF8.GetByteCount(body));
            if (string.IsNullOrWhiteSpace(body))
            {
                return isFallback
                    ? new Answer(null, $"{scheme} {code} with an empty answer")
                    : new Answer(new UpdateInfo("", Array.Empty<UpdatePackage>()) { ServerAnswer = $"{scheme} {code}, empty answer (no updates)" }, null);
            }
            try
            {
                var (packages, listed) = ParseVersionXmlDetailed(body);
                var answer = $"{scheme} {code}, {size}, {listed} update(s) listed";
                if (listed > packages.Count) answer += $", {listed - packages.Count} ignored (not hosted by playstation.net)";
                return new Answer(new UpdateInfo("", packages) { ServerAnswer = answer }, null);
            }
            catch (FormatException ex)
            {
                var snippet = Regex.Replace(body.Trim(), @"\s+", " ");
                if (snippet.Length > 80) snippet = snippet[..80] + "…";
                return new Answer(null, $"The update server sent something that isn't an update list ({scheme} {code}, {ex.Message}): \"{snippet}\"");
            }
        }
    }

    /// <summary>Parse a <c>-ver.xml</c> document; also returns how many packages were listed before filtering.</summary>
    public static (IReadOnlyList<UpdatePackage> Packages, int Listed) ParseVersionXmlDetailed(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return (Array.Empty<UpdatePackage>(), 0);
        XDocument doc;
        try { doc = XDocument.Parse(xml.Trim('\uFEFF', ' ', '\r', '\n', '\t')); }
        catch (System.Xml.XmlException) { throw new FormatException("not XML"); }
        if (doc.Root?.Name.LocalName != "titlepatch") throw new FormatException($"unexpected <{doc.Root?.Name.LocalName}> document");
        var all = doc.Root.Descendants().Where(e => e.Name.LocalName == "package").ToList();
        var packages = all
            .Select(p =>
            {
                var url = (string?)p.Attribute("url") ?? "";
                long.TryParse((string?)p.Attribute("size"), out var size);
                var sha = (string?)p.Attribute("sha1sum");
                // Some entries carry an alternative <url url=".." size=".." sha1sum=".."/> child.
                if (!IsAllowedUrl(url) && p.Elements().FirstOrDefault(e => e.Name.LocalName == "url") is { } alt && IsAllowedUrl((string?)alt.Attribute("url")))
                {
                    url = (string)alt.Attribute("url")!;
                    long.TryParse((string?)alt.Attribute("size"), out size);
                    sha = (string?)alt.Attribute("sha1sum") ?? sha;
                }
                return new UpdatePackage((string?)p.Attribute("version") ?? "", size, sha, url, (string?)p.Attribute("ps3_system_ver"));
            })
            .Where(p => IsAllowedUrl(p.Url))
            .GroupBy(p => p.Version).Select(g => g.Last())
            .OrderBy(p => p.Version, StringComparer.Ordinal)
            .ToList();
        return (packages, all.Count);
    }

    private static bool IsAllowedUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https") && IsAllowedPackageHost(u.Host);

    /// <summary>Parse a <c>-ver.xml</c> document: titlepatch/tag/package[@version,@size,@sha1sum,@url,@ps3_system_ver].</summary>
    public static IReadOnlyList<UpdatePackage> ParseVersionXml(string xml) => ParseVersionXmlDetailed(xml).Packages;

    /// <summary>Update packages may only come from Sony's servers (or the test server set via PS3D2P_UPDATE_BASE).</summary>
    public static bool IsAllowedPackageHost(string host) =>
        host.Equals("playstation.net", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".playstation.net", StringComparison.OrdinalIgnoreCase)
        || (Uri.TryCreate(BaseUrl, UriKind.Absolute, out var b) && host.Equals(b.Host, StringComparison.OrdinalIgnoreCase));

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
                HttpResponseMessage r;
                try { r = await Http.Value.GetAsync(pkg.Url, HttpCompletionOption.ResponseHeadersRead, ct); }
                catch (HttpRequestException ex) { throw new IOException($"Could not download update {pkg.Version}: {Describe(ex)}", ex); }
                using (var resp = r)
                {
                    if (!resp.IsSuccessStatusCode)
                        throw new IOException($"Could not download update {pkg.Version}: the server answered {(int)resp.StatusCode} {resp.ReasonPhrase}.");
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
