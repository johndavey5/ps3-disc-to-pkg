using System.Net;

namespace PS3DiscToPkg.Core;

/// <summary>
/// Downloads box art for a title ID from GameTDB (art.gametdb.com/ps3/&lt;type&gt;/&lt;region&gt;/&lt;ID&gt;.jpg)
/// and caches it locally. Only the title ID is sent.
/// </summary>
public static class CoverArt
{
    /// <summary>Override with the PS3D2P_ART_BASE environment variable (used by tests).</summary>
    public static string BaseUrl { get; set; } =
        Environment.GetEnvironmentVariable("PS3D2P_ART_BASE") ?? "https://art.gametdb.com/ps3";

    private static readonly Lazy<HttpClient> Http = new(() =>
    {
        var c = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("PS3DiscToPkg/1.2 (+https://github.com/johndavey5/ps3-disc-to-pkg)");
        return c;
    });

    public static string CacheFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) is { Length: > 0 } d ? d : Path.GetTempPath(),
        "PS3DiscToPkg", "covers");

    /// <summary>GameTDB region folders to try, most likely first, based on the 3rd letter of the title ID.</summary>
    public static IReadOnlyList<string> RegionsFor(string titleId) => (titleId.Length >= 3 ? titleId[2] : 'U') switch
    {
        'U' => new[] { "US", "EN" },
        'E' => new[] { "EN", "FR", "DE", "ES", "IT", "NL", "PT", "AU", "RU", "US" },
        'J' => new[] { "JA", "US", "EN" },
        'K' => new[] { "KO", "ZH", "JA", "US", "EN" },
        'A' or 'H' => new[] { "ZH", "KO", "JA", "US", "EN" },
        _ => new[] { "US", "EN", "JA" },
    };

    public static IEnumerable<string> CandidateUrls(string titleId)
    {
        foreach (var type in new[] { "coverHQ", "coverM", "cover" })
            foreach (var region in RegionsFor(titleId))
                yield return $"{BaseUrl.TrimEnd('/')}/{type}/{region}/{titleId}.jpg";
    }

    /// <summary>Returns JPEG bytes, or null if no art exists / the site is unreachable.</summary>
    public static async Task<byte[]?> GetAsync(string titleId, Action<string>? log = null, CancellationToken ct = default)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(titleId, "^[A-Z]{4}[0-9]{5}$")) return null;
        var cacheFile = Path.Combine(CacheFolder, titleId + ".jpg");
        try
        {
            if (File.Exists(cacheFile) && new FileInfo(cacheFile).Length > 0) return await File.ReadAllBytesAsync(cacheFile, ct);
        }
        catch (IOException) { }

        foreach (var url in CandidateUrls(titleId))
        {
            try
            {
                using var resp = await Http.Value.GetAsync(url, ct);
                if (resp.StatusCode == HttpStatusCode.NotFound) continue;
                if (!resp.IsSuccessStatusCode) continue;
                var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
                if (!IsImage(bytes)) continue;
                try
                {
                    Directory.CreateDirectory(CacheFolder);
                    await File.WriteAllBytesAsync(cacheFile, bytes, ct);
                }
                catch (IOException) { }
                log?.Invoke($"Cover art downloaded ({url[(BaseUrl.Length + 1)..]})");
                return bytes;
            }
            catch (HttpRequestException ex)
            {
                log?.Invoke($"Cover art: could not reach {new Uri(url).Host} ({ex.Message})");
                return null; // offline - don't try every URL
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                log?.Invoke("Cover art: request timed out");
                return null;
            }
        }
        log?.Invoke($"No cover art found for {titleId}");
        return null;
    }

    private static bool IsImage(byte[] b) =>
        b.Length > 8 && ((b[0] == 0xFF && b[1] == 0xD8) || (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47));
}
