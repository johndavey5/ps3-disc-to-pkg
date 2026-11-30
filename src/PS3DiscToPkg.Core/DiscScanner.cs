namespace PS3DiscToPkg.Core;

public sealed record DetectedDisc(string Root, string Label);

/// <summary>Finds optical drives that currently contain a PS3 disc.</summary>
public static class DiscScanner
{
    public static IReadOnlyList<DetectedDisc> Scan()
    {
        var result = new List<DetectedDisc>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.CDRom || !d.IsReady) continue;
                bool ps3 = File.Exists(Path.Combine(d.RootDirectory.FullName, "PS3_DISC.SFB"))
                           || Directory.Exists(Path.Combine(d.RootDirectory.FullName, "PS3_GAME"));
                if (ps3) result.Add(new DetectedDisc(d.RootDirectory.FullName, $"{d.Name} {d.VolumeLabel}".Trim()));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return result;
    }
}
