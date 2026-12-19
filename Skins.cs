using System.IO;
using System.Text.Json;

namespace RiftLive;

public record SkinOwnership(bool Owned);

// One entry of the client skin carousel; only the fields Rift Live uses are kept.
public record CarouselSkin(int Id, string? Name, int ChampionId, bool Disabled, bool IsBase, SkinOwnership? Ownership, string? TilePath = null)
{
    public string Title => string.IsNullOrWhiteSpace(Name) ? "Skin " + Id : Name;
    // The client serves its own asset tree, so no CDN version has to be known.
    public string TileAsset => string.IsNullOrWhiteSpace(TilePath)
        ? $"/lol-game-data/assets/v1/champion-tiles/{ChampionId}/{Id}.jpg" : TilePath;
}

// The client rejects skins you do not own, so only owned ones are offered; the last pick per champion is remembered.
public static class SkinPicks
{
    public static CarouselSkin[] Owned(CarouselSkin[] all) => all
        .Where(s => s.Ownership?.Owned == true && !s.Disabled)
        .OrderBy(s => s.Id)
        .ToArray();

    public static string FilePath => Path.Combine(Path.GetDirectoryName(RiotSettings.KeyFile)!, "skins.json");

    public static Dictionary<int, int> Load()
    {
        try { return JsonSerializer.Deserialize<Dictionary<int, int>>(File.ReadAllText(FilePath)) ?? []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    public static void Save(Dictionary<int, int> picks)
    {
        try
        {
            var folder = Path.GetDirectoryName(FilePath)!;
            Directory.CreateDirectory(folder);
            var temp = Path.Combine(folder, Path.GetRandomFileName());
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(picks));
                File.Move(temp, FilePath, true);
            }
            finally { File.Delete(temp); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
