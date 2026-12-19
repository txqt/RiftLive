using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace RiftLive;

// arammeta.com publishes per-champion ARAM Mayhem augment performance as public JSON.
public record MayhemAugment(int Id, string Rarity, int Games, double WinRate, double PickRate, double Score)
{
    public Augment? Info => Augment.Find(Id);
    public string Name => Info?.Name ?? Lang.T("Augment.Number", Id);
    public string Color => Info?.Color ?? Palette.Hex("Accent.Neutral");
    static string Percent(double value) => (value * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%";
    // Absolute grade from this augment's place in the champion's pool, not from the current offer.
    public string Grade(IReadOnlyCollection<MayhemAugment> pool)
    {
        if (pool.Count == 0) return "?";
        var share = (double)pool.Count(a => a.Score > Score) / pool.Count;
        return share <= 0.05 ? "S" : share <= 0.2 ? "A" : share <= 0.5 ? "B" : share <= 0.8 ? "C" : "D";
    }

    public string Line => Lang.T("Augment.Line", Percent(WinRate), Percent(PickRate), Games.ToString("N0", CultureInfo.InvariantCulture));

    static readonly string[] Sources =
    [
        "https://arammeta.com/api/champions/{0}.json",
        "https://cdn.jsdelivr.net/gh/Lanternko/arammeta@main/docs/api/champions/{0}.json"
    ];

    record Row(int Id, int G, double Wr, double Pick, double Score);

    public static async Task<MayhemAugment[]> Load(int championId, CancellationToken token)
    {
        Exception? last = null;
        foreach (var source in Sources)
        {
            try
            {
                return Parse(await Meta.Fetch(string.Format(source, championId), token));
            }
            catch (Exception ex) when (!token.IsCancellationRequested &&
                ex is HttpRequestException or JsonException or TaskCanceledException)
            {
                last = ex;
            }
        }
        throw last ?? new HttpRequestException();
    }

    public static MayhemAugment[] Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var rows = new List<MayhemAugment>();
        foreach (var group in doc.RootElement.GetProperty("top").EnumerateObject())
        {
            var rarity = group.Name switch { "kGold" => "Gold", "kPrismatic" => "Prismatic", _ => "Silver" };
            foreach (var item in group.Value.EnumerateArray())
            {
                var row = item.Deserialize<Row>(new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new JsonException();
                if (row.G >= 100) rows.Add(new(row.Id, rarity, row.G, row.Wr, row.Pick, row.Score));
            }
        }
        return rows.OrderByDescending(r => r.Score).ToArray();
    }

    // The overlay never goes to the network: champ select prefetches here and the match reads this file.
    public static string CachePath => Path.Combine(Path.GetDirectoryName(Preferences.FilePath)!, "mayhem-augments.json");

    record Entry(DateTimeOffset Saved, MayhemAugment[] Rows);

    static readonly HashSet<int> Fetching = [];

    public static MayhemAugment[]? Cached(int championId) => Cached(CachePath, championId);

    public static MayhemAugment[]? Cached(string path, int championId) =>
        Read(path).TryGetValue(championId.ToString(CultureInfo.InvariantCulture), out var entry) ? entry.Rows : null;

    public static void Store(string path, int championId, MayhemAugment[] rows)
    {
        var cache = Read(path);
        cache[championId.ToString(CultureInfo.InvariantCulture)] = new Entry(DateTimeOffset.UtcNow, rows);
        File.WriteAllText(path, JsonSerializer.Serialize(cache));
    }

    // A broken or missing cache is the same as no cache: the next prefetch fills it.
    static Dictionary<string, Entry> Read(string path)
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(path)) ?? []
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    // Warms the cache during champ select so the match does not wait on the network.
    public static async Task Prefetch(int championId, CancellationToken token)
    {
        const int hours = 6;
        if (!Fetching.Add(championId)) return;
        try
        {
            if (Read(CachePath).TryGetValue(championId.ToString(CultureInfo.InvariantCulture), out var entry) &&
                DateTimeOffset.UtcNow - entry.Saved < TimeSpan.FromHours(hours)) return;
            Store(CachePath, championId, await Load(championId, token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException or IOException or UnauthorizedAccessException) { }
        finally { Fetching.Remove(championId); }
    }
}
