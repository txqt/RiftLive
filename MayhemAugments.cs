using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RiftLive;

// arammeta.com publishes per-champion ARAM Mayhem augment performance as public JSON.
public record MayhemAugment(int Id, string Rarity, int Games, double? WinRate, double? PickRate, double Score, bool FromAramgg = false)
{
    public Augment? Info => Augment.Find(Id);
    public string Name => Info?.Name ?? Lang.T("Augment.Number", Id);
    public string Color => Info?.Color ?? Palette.Hex("Accent.Neutral");
    public static string Percent(double? value) => value is double rate ? (rate * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%" : "—";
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
        MayhemAugment[]? primary = null;
        Exception? last = null;
        try { primary = await LoadArammeta(championId, token); }
        catch (Exception ex) when (!token.IsCancellationRequested) { last = ex; }
        // A failed second source must never throw away a good first one: the champion then keeps its stats.
        try { return primary == null ? await LoadAramkit(championId, token) : Merge(primary, await LoadAramkit(championId, token)); }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            if (primary != null) return primary;
            throw last ?? ex;
        }
    }

    static async Task<MayhemAugment[]> LoadArammeta(int championId, CancellationToken token)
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

    const string AramkitSite = "https://aramkit.com/en-US/champions", AramkitCdn = "https://data.aramkit.com";
    const string PatchToken = @"(\d+\.\d+)-(\d{8}-[0-9a-f]{12})";

    // ARAMKit serves the same per-champion numbers under a CDN path that carries the patch token from its page.
    static async Task<MayhemAugment[]> LoadAramkit(int championId, CancellationToken token)
    {
        var html = await Meta.Fetch(AramkitSite, token);
        var version = Regex.Match(html, PatchToken);
        if (!version.Success) throw new FormatException();
        var json = await Meta.Fetch($"{AramkitCdn}/data/{version.Groups[1].Value}-{version.Groups[2].Value}/stats/all/champion-details/{championId}.json", token);
        return ParseAramkit(json);
    }

    // {"augments":{"all":[{"id":1388,"rank":1,"sampleCount":103543,"winRate":0.5634,"pickRate":0.0638}]}}
    public static MayhemAugment[] ParseAramkit(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("augments", out var augments) || augments.ValueKind != JsonValueKind.Object ||
            !augments.TryGetProperty("all", out var all) || all.ValueKind != JsonValueKind.Array) throw new JsonException();
        var rows = new List<MayhemAugment>();
        foreach (var item in all.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("id", out var id) || !id.TryGetInt32(out int augment) ||
                !item.TryGetProperty("sampleCount", out var sample) || !sample.TryGetInt32(out int games) ||
                !item.TryGetProperty("winRate", out var win) || !win.TryGetDouble(out double winRate) ||
                !item.TryGetProperty("pickRate", out var pick) || !pick.TryGetDouble(out double pickRate) ||
                !item.TryGetProperty("rank", out var rank) || !rank.TryGetInt32(out int place)) continue;
            if (games < 100) continue;
            rows.Add(new(augment, Augment.Find(augment)?.Rarity ?? "", games, winRate, pickRate, -place));
        }
        return rows.OrderByDescending(row => row.Score).ToArray();
    }

    // Both sources rank the same augments, each on its own scale: keep each row's standing within its source,
    // so neither source's unit swamps the other and a shared id is kept once (the first source wins).
    public static MayhemAugment[] Merge(MayhemAugment[] primary, MayhemAugment[] extra)
    {
        var all = primary.Concat(extra.Where(row => primary.All(other => other.Id != row.Id))).ToArray();
        double Standing(MayhemAugment row)
        {
            var source = primary.Any(other => other.Id == row.Id) ? primary : extra;
            int index = Array.FindIndex(source, other => other.Id == row.Id);
            return 1 - index / (double)Math.Max(1, source.Length);
        }
        return all.Select(row => row with { Score = Standing(row) }).OrderByDescending(row => row.Score).ToArray();
    }

    public static MayhemAugment[] Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var rows = new List<MayhemAugment>();
        if (!doc.RootElement.TryGetProperty("top", out var top) || top.ValueKind != JsonValueKind.Object) throw new JsonException();
        foreach (var group in top.EnumerateObject())
        {
            if (group.Value.ValueKind != JsonValueKind.Array) continue;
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

    // Persist only stats, not computed display properties like Info and its WPF icon.
    static readonly JsonSerializerOptions CacheJson = new() { IgnoreReadOnlyProperties = true };

    static readonly HashSet<int> Fetching = [];

    // Why the last prefetch stored nothing; the overlay logs it next to the augment pool.
    public static string? LastError { get; private set; }

    public static MayhemAugment[] Cached(int championId) =>
        ForOverlay(Cached(CachePath, championId) ?? [], Aramgg.Cached(championId));

    public static MayhemAugment[] ForOverlay(MayhemAugment[] local, Aramgg.Stat[] remote)
    {
        // Local sources use different score units, including negative ranks.
        var rows = new Dictionary<int, MayhemAugment>();
        foreach (var row in local)
        {
            var better = local.Count(other => other.Score > row.Score);
            rows[row.Id] = row with { Score = 1 - better / (double)Math.Max(1, local.Length - 1) };
        }
        foreach (var stat in remote)
        {
            var score = 1 - (stat.Rank - 1) / (double)Math.Max(1, stat.Total - 1);
            rows[stat.Id] = new(stat.Id, Augment.Find(stat.Id)?.Rarity ?? "", stat.Games, stat.Win, stat.Pick, score, true);
        }
        return rows.Values.OrderByDescending(row => row.Score).ToArray();
    }

    public static MayhemAugment[]? Cached(string path, int championId) =>
        Read(path).TryGetValue(championId.ToString(CultureInfo.InvariantCulture), out var entry) ? entry.Rows : null;

    public static void Store(string path, int championId, MayhemAugment[] rows)
    {
        var cache = Read(path);
        cache[championId.ToString(CultureInfo.InvariantCulture)] = new Entry(DateTimeOffset.UtcNow, rows);
        File.WriteAllText(path, JsonSerializer.Serialize(cache, CacheJson));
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
            LastError = null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { LastError = ex.GetType().Name + ": " + ex.Message; }
        finally { Fetching.Remove(championId); }
    }
}
