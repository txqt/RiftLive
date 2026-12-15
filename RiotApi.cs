using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace RiftLive;

public record Rank(string QueueType, string Tier, [property: JsonPropertyName("rank")] string RankName,
    int LeaguePoints, int Wins, int Losses)
{
    public string Label => $"{Tier} {RankName}  ·  {LeaguePoints} LP";
    public string Record => Wins + Losses == 0 ? "No ranked matches" :
        $"{Wins}W  {Losses}L  ·  {100.0 * Wins / (Wins + Losses):0.#}% win rate";
}

public record RecentGame(string Champion, bool Won, string Queue, DateTimeOffset Played, long Seconds,
    Scores Stats, int Gold, Participant[] Players)
{
    public ImageSource? Portrait => Portraits.Get(null, Champion);
    public string Initial => Champion[..1];
    public string Result => Won ? "Victory" : "Defeat";
    public string Color => Won ? "#56E2C6" : "#FF8291";
    public string Date => Played.LocalDateTime.ToString("MMM d, yyyy · HH:mm", System.Globalization.CultureInfo.InvariantCulture);
    public string Duration => $"{Seconds / 60}:{Seconds % 60:00}";
    public string Pace => Seconds == 0 ? "—" : $"{Stats.CreepScore * 60.0 / Seconds:0.0} CS/min";
    public Result? Source { get; init; }
    public bool HasSource => Source != null;
    public string Rank { get; init; } = "";
}

public record Participant(string Puuid, string ChampionName, bool Win, int Kills, int Deaths, int Assists,
    int TotalMinionsKilled, int NeutralMinionsKilled, int GoldEarned, int TeamId, string? RiotIdGameName,
    string? RiotIdTagline, int TotalDamageDealtToChampions)
{
    public Scores Stats => new(Kills, Deaths, Assists, TotalMinionsKilled + NeutralMinionsKilled);
    public string? LocalLabel { get; init; }
    public string Name => LocalLabel ?? (string.IsNullOrEmpty(RiotIdGameName) ? "Unknown player" :
        string.IsNullOrEmpty(RiotIdTagline) ? RiotIdGameName : $"{RiotIdGameName}#{RiotIdTagline}");
    public string Rank { get; init; } = "";
    public System.Windows.Media.ImageSource? Portrait => Portraits.Get(null, ChampionName);
    public string Summary => $"{Stats.Line}  ·  {Stats.CreepScore} CS  ·  {TotalDamageDealtToChampions:N0} dmg  ·  {GoldEarned:N0} gold";
    public string TeamColor => TeamId switch { 100 => "#75B6FF", 200 => "#FF8291", _ => "#ABBBCE" };
    public string RankColor => Rank switch { "MVP" => "#F8CF7D", "SVP" => "#C0C8D4", _ => "#ABBBCE" };
    public int PlayerSubteamId { get; init; }
    public int SubteamPlacement { get; init; }
    public string Team => PlayerSubteamId > 0 ? $"Team {PlayerSubteamId}" + (SubteamPlacement > 0 ? $" · #{SubteamPlacement}" : "") :
        TeamId switch { 100 => "Blue", 200 => "Red", 0 => "Unknown", _ => $"Team {TeamId}" };
}

public record Profile(string RiotId, string Platform, int Level, Rank? Solo, Rank? Flex, List<RecentGame> Games, string? Warning)
{
    public LpHistory? Lp { get; init; }
}

public class RiotApi(HttpClient client)
{
    public static readonly IReadOnlyDictionary<string, string> Regions = new Dictionary<string, string>
    {
        ["VN2"] = "sea", ["SG2"] = "sea", ["TW2"] = "sea", ["OC1"] = "sea",
        ["KR"] = "asia", ["JP1"] = "asia",
        ["NA1"] = "americas", ["BR1"] = "americas", ["LA1"] = "americas", ["LA2"] = "americas",
        ["EUW1"] = "europe", ["EUN1"] = "europe", ["TR1"] = "europe", ["RU"] = "europe", ["ME1"] = "europe"
    };
    DateTimeOffset retryAfter;
    // Repeated searches of the same player hit this instead of the Riot API; ranks and history stay fresh enough for 30 s.
    readonly Dictionary<string, (DateTime Until, object Value)> cached = [];
    const int CacheSeconds = 30;

    record Account(string Puuid, string GameName, string TagLine);
    record Summoner(int SummonerLevel);
    record GameInfo(long GameStartTimestamp, long GameDuration, int QueueId, string GameMode, Participant[] Participants);
    record GameData(GameInfo Info);

    public async Task CheckAccess(string platform, string key, CancellationToken token)
    {
        if (!Regions.ContainsKey(platform)) throw new ArgumentException("Select a League server.");
        var response = await Get<JsonDocument>(platform.ToLowerInvariant(), "lol/status/v4/platform-data", key, token);
        using (response)
        {
            if (response.RootElement.ValueKind != JsonValueKind.Object || !response.RootElement.TryGetProperty("id", out _))
                throw new JsonException();
        }
    }

    async Task<T> Get<T>(string cluster, string path, string key, CancellationToken token) where T : class
    {
        if (string.IsNullOrWhiteSpace(key) || key.Any(char.IsControl))
            throw new ArgumentException("Add a valid Riot API key first.");
        if (retryAfter > DateTimeOffset.UtcNow) throw RateLimit();
        var cacheKey = cluster + "/" + path;
        // JsonDocument is excluded: its caller disposes it.
        if (typeof(T) != typeof(JsonDocument) && cached.TryGetValue(cacheKey, out var hit) && hit.Until > DateTime.UtcNow && hit.Value is T cachedValue)
            return cachedValue;
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{cluster}.api.riotgames.com/{path}");
        request.Headers.Add("X-Riot-Token", key);
        using var response = await client.SendAsync(request, token);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retry = response.Headers.RetryAfter;
            retryAfter = retry?.Date ?? DateTimeOffset.UtcNow.Add(retry?.Delta ?? TimeSpan.FromSeconds(30));
            throw RateLimit();
        }
        response.EnsureSuccessStatusCode();
        var value = await response.Content.ReadFromJsonAsync<T>(cancellationToken: token) ?? throw new JsonException();
        if (typeof(T) != typeof(JsonDocument)) cached[cacheKey] = (DateTime.UtcNow.AddSeconds(CacheSeconds), value);
        return value;
    }

    internal static string[] PlayerId(string id)
    {
        var parts = id.Split('#', StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || parts.Any(p => p.Length is 0 or > 64 || p is "." or ".." || p.Any(char.IsControl)))
            throw new ArgumentException("Enter a Riot ID including the tag, for example Riverlight#MID.");
        return parts;
    }

    public async Task<Profile> Lookup(string id, string platform, string key, CancellationToken token)
    {
        var parts = PlayerId(id);
        if (!Regions.TryGetValue(platform, out var region))
            throw new ArgumentException("Select a League server.");
        Task<T> Fetch<T>(string host, string path) where T : class => Get<T>(host, path, key, token);

        // Account-v1 uses ASIA for SEA players; Match-v5 has its own SEA cluster.
        var account = await Fetch<Account>(region == "sea" ? "asia" : region,
            $"riot/account/v1/accounts/by-riot-id/{Uri.EscapeDataString(parts[0])}/{Uri.EscapeDataString(parts[1])}");
        if (string.IsNullOrWhiteSpace(account.Puuid) || account.Puuid is "." or "..") throw new JsonException();
        var puuid = Uri.EscapeDataString(account.Puuid);
        var host = platform.ToLowerInvariant();
        var summoner = await Fetch<Summoner>(host, $"lol/summoner/v4/summoners/by-puuid/{puuid}");
        var ranks = await Fetch<Rank[]>(host, $"lol/league/v4/entries/by-puuid/{puuid}");
        Rank? RankFor(string queue) => ranks.FirstOrDefault(r => r?.QueueType == queue);

        var games = new List<RecentGame>();
        string? warning = null;
        try
        {
            var ids = await Fetch<string[]>(region, $"lol/match/v5/matches/by-puuid/{puuid}/ids?start=0&count=10");
            foreach (var matchId in ids.Take(10))
            {
                if (string.IsNullOrWhiteSpace(matchId) || matchId is "." or "..") throw new JsonException();
                GameData match;
                try { match = await Fetch<GameData>(region, $"lol/match/v5/matches/{Uri.EscapeDataString(matchId)}"); }
                catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) { continue; }
                var info = match.Info;
                var player = info?.Participants?.FirstOrDefault(p => p?.Puuid == account.Puuid);
                if (info == null || player == null || string.IsNullOrWhiteSpace(player.ChampionName)
                    || info.GameDuration < 0 || info.GameStartTimestamp is < 0 or > 253402300799999)
                    throw new JsonException();
                var mode = Meta.BotLabel(info.QueueId) ?? info.QueueId switch
                {
                    420 => "Ranked Solo/Duo", 440 => "Ranked Flex", 400 => "Normal Draft", 450 => "ARAM", 2400 => "ARAM Mayhem",
                    480 => "Swiftplay", 490 => "Quickplay", 710 => "Ranked 5v5", 1700 or 1710 or 1740 or 1750 => "Arena", _ => info.GameMode
                };
                var players = info.Participants.OfType<Participant>();
                if (info.GameMode == "CHERRY" || Meta.ModeFor(info.QueueId) == "arena")
                    players = players.Select(p => p with { TeamId = 0 }).OrderBy(p => p.PlayerSubteamId);
                else players = players.OrderBy(p => p.TeamId);
                games.Add(new(player.ChampionName, player.Win, mode, DateTimeOffset.FromUnixTimeMilliseconds(info.GameStartTimestamp),
                    info.GameDuration, player.Stats, player.GoldEarned, players.ToArray()));
            }
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
        {
            warning = $"{ex.Message} Showing {games.Count} loaded games.";
        }
        return new($"{account.GameName}#{account.TagLine}", platform, summoner.SummonerLevel,
            RankFor("RANKED_SOLO_5x5"), RankFor("RANKED_FLEX_SR"), games, warning);
    }

    HttpRequestException RateLimit() => new(
        $"Riot rate limit reached. Try again in {Math.Max(1, Math.Ceiling((retryAfter - DateTimeOffset.UtcNow).TotalSeconds))} seconds.",
        null, HttpStatusCode.TooManyRequests);
}
