using System.Text;
using System.Text.RegularExpressions;
using PS3DiscToPkg.Core.Sources;

namespace PS3DiscToPkg.Core;

/// <summary>Thrown when the disc is encrypted and no matching key was found.</summary>
public sealed class DiscKeyRequiredException(string? titleId, string message) : Exception(message)
{
    public string? TitleId { get; } = titleId;
}

public sealed record OpenedDisc(IGameSource Source, GameInfo Info, DiscKey? Key);

/// <summary>
/// Opens a drive / folder / ISO. Plain (already decrypted) data is used directly.
/// Encrypted PS3 discs and ISOs are read sector-by-sector and decrypted on the fly
/// with the disc key (supplied, or found automatically in the keys folders).
/// </summary>
public static class DiscOpener
{
    public static OpenedDisc Open(string path, DiscKey? key = null, Action<string>? log = null,
        IEnumerable<string>? keyFolders = null)
    {
        log ??= _ => { };
        string? titleId = null;

        if (key == null)
        {
            var src = GameSource.Open(path);
            try
            {
                return new OpenedDisc(src, DiscConverter.Inspect(src), null);
            }
            catch (SourceEncryptedException)
            {
                titleId = ReadSfbTitleId(src);
                src.Dispose();
            }
            catch
            {
                src.Dispose();
                throw;
            }

            log($"Disc data is encrypted{(titleId != null ? $" ({titleId})" : "")}. Looking for a disc key...");
            key = titleId != null ? DiscKeys.FindForTitle(titleId, keyFolders) : null;
            if (key != null)
            {
                log($"Found disc key: {key.Source}");
            }
            else
            {
                // Title unknown or no file named after it: try every key we have.
                foreach (var candidate in DiscKeys.AllKeys(keyFolders))
                {
                    if (titleId != null && candidate.TitleId != null && candidate.TitleId != titleId) continue;
                    try
                    {
                        var opened = Open(path, candidate, _ => { }, keyFolders);
                        log($"Found disc key: {candidate.Source}");
                        return opened;
                    }
                    catch (DiscKeyRequiredException) { }
                }
                throw new DiscKeyRequiredException(titleId,
                    $"This disc is encrypted. Load its disc key (.ird or .dkey) for {titleId ?? "this game"}, " +
                    "or put the file in the 'keys' folder and press refresh.");
            }
        }

        var reader = OpenSectorReader(path);
        try
        {
            if (!DecryptingSectorReader.HasRegionMap(reader))
                throw new InvalidDataException("This disc / image has no PS3 encryption region map. It cannot be decrypted with a disc key.");
            var dec = new DecryptingSectorReader(reader, key.Key);
            var iso = new IsoSource(dec);
            titleId ??= ReadSfbTitleId(iso);
            if (key.TitleId != null && titleId != null && key.TitleId != titleId)
            {
                iso.Dispose();
                throw new DiscKeyRequiredException(titleId, $"The key file is for {key.TitleId}, but this disc is {titleId}.");
            }
            try
            {
                var info = DiscConverter.Inspect(iso);
                log($"Decrypting with key from {key.Source} ({dec.EncryptedRegions.Count} encrypted regions).");
                return new OpenedDisc(iso, info, key);
            }
            catch (SourceEncryptedException)
            {
                iso.Dispose();
                throw new DiscKeyRequiredException(titleId, "The disc key is wrong: the data is still unreadable after decryption.");
            }
        }
        catch
        {
            // Readers tolerate being disposed twice (IsoSource also disposes on failure).
            try { reader.Dispose(); } catch { }
            throw;
        }
    }

    /// <summary>Open raw sectors: an .iso file or a physical optical drive.</summary>
    public static ISectorReader OpenSectorReader(string path)
    {
        if (File.Exists(path) && path.EndsWith(".iso", StringComparison.OrdinalIgnoreCase))
            return new FileSectorReader(path);
        if (OperatingSystem.IsWindows())
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full);
            if (root != null && string.Equals(full.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                && new DriveInfo(root).DriveType == DriveType.CDRom)
                return new DriveSectorReader(root);
        }
        else
        {
            if (path.StartsWith("/dev/") && File.Exists(path)) return new DriveSectorReader(path);
            var dev = LinuxDeviceForMount(path);
            if (dev != null) return new DriveSectorReader(dev);
        }
        throw new InvalidOperationException(
            "Encrypted data can only be decrypted from a Blu-ray drive or an .iso image, not from a copied folder.");
    }

    private static string? LinuxDeviceForMount(string path)
    {
        try
        {
            var full = Path.GetFullPath(path).TrimEnd('/');
            foreach (var line in File.ReadLines("/proc/mounts"))
            {
                var parts = line.Split(' ');
                if (parts.Length > 2 && parts[1].Replace("\\040", " ") == full && parts[0].StartsWith("/dev/")) return parts[0];
            }
        }
        catch { }
        return null;
    }

    /// <summary>The title ID stored in PS3_DISC.SFB (e.g. "BLUS-30443" -> "BLUS30443"). This file is never encrypted.</summary>
    public static string? ReadSfbTitleId(IGameSource src)
    {
        try
        {
            if (!src.Exists("PS3_DISC.SFB")) return null;
            var text = Encoding.ASCII.GetString(src.ReadAll("PS3_DISC.SFB"));
            var m = Regex.Match(text, "([A-Z]{4})-?([0-9]{5})");
            return m.Success ? m.Groups[1].Value + m.Groups[2].Value : null;
        }
        catch { return null; }
    }
}
