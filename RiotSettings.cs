using System.IO;

namespace RiftLive;

public static class RiotSettings
{
    public static readonly string KeyFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RiftLive", ".env");

    public static string? ReadKey()
    {
        if (!File.Exists(KeyFile)) return null;
        foreach (var line in File.ReadLines(KeyFile))
        {
            var parts = line.Split('=', 2);
            if (parts.Length == 2 && parts[0].Trim() == "RIOT_API_KEY")
                return parts[1].Trim().Trim('"', '\'');
        }
        return null;
    }

    public static void SaveKey(string key)
    {
        if (!key.StartsWith("RGAPI-", StringComparison.Ordinal) || !Guid.TryParseExact(key[6..], "D", out _)
            || key.Any(char.IsWhiteSpace))
            throw new ArgumentException("Enter a Riot API key starting with RGAPI-.");
        Directory.CreateDirectory(Path.GetDirectoryName(KeyFile)!);
        var lines = File.Exists(KeyFile) ? File.ReadAllLines(KeyFile).ToList() : new List<string>();
        lines.RemoveAll(line => line.Split('=', 2)[0].Trim() == "RIOT_API_KEY");
        lines.Add("RIOT_API_KEY=" + key);
        var temp = KeyFile + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllLines(temp, lines);
            File.Move(temp, KeyFile, true);
        }
        finally { File.Delete(temp); }
    }

    public static string? LeagueFolder()
    {
        var metadata = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Riot Games", "Metadata", "league_of_legends.live", "league_of_legends.live.product_settings.yaml");
        try
        {
            var folder = Setting(metadata, "product_install_full_path");
            if (folder == null || !Path.IsPathFullyQualified(folder) || Path.GetPathRoot(folder)?.Length != 3)
                return null;
            return folder;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public static string? DetectPlatform()
    {
        var folder = LeagueFolder();
        if (folder == null) return null;
        try
        {
            var region = Setting(Path.Combine(folder, "Config", "LeagueClientSettings.yaml"), "region")?.ToUpperInvariant();
            return region != null && RiotApi.Regions.ContainsKey(region) ? region : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    static string? Setting(string path, string name)
    {
        foreach (var line in File.ReadLines(path))
        {
            var parts = line.Split(':', 2);
            if (parts.Length == 2 && parts[0].Trim() == name)
                return parts[1].Trim().Trim('"', '\'');
        }
        return null;
    }
}
