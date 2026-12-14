using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace RiftLive;

// arammeta.com publishes per-champion ARAM Mayhem augment performance as public JSON.
public record MayhemAugment(int Id, string Rarity, int Games, double WinRate, double PickRate, double Score)
{
    public Augment? Info => Augment.Find(Id);
    public string Name => Info?.Name ?? $"Augment {Id}";
    public string Color => Info?.Color ?? "#ABBBCE";
    static string Percent(double value) => (value * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%";
    // Absolute grade from this augment's place in the champion's pool, not from the current offer.
    public string Grade(IReadOnlyCollection<MayhemAugment> pool)
    {
        if (pool.Count == 0) return "?";
        var share = (double)pool.Count(a => a.Score > Score) / pool.Count;
        return share <= 0.05 ? "S" : share <= 0.2 ? "A" : share <= 0.5 ? "B" : share <= 0.8 ? "C" : "D";
    }

    public string Line => $"{Percent(WinRate)} win · {Percent(PickRate)} pick · {Games.ToString("N0", CultureInfo.InvariantCulture)} games";

    static readonly HttpClient Http = Create();

    static HttpClient Create()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("RiftLive/1.0");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return http;
    }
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
                return Parse(await Http.GetStringAsync(string.Format(source, championId), token));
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
}
