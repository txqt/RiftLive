using System.Net.Http;
using System.Net.Http.Json;

namespace RiftLive;

public record PlayQueue(int Id, string? Name, string? GameSelectModeGroup, bool IsEnabled = false,
    bool IsVisible = false, string? QueueAvailability = null, bool IsCustom = false, string? Category = null,
    string? Type = null, string? Description = null, string? ShortName = null)
{
    public bool Available => Id > 0 && !IsCustom && IsEnabled && IsVisible &&
        string.Equals(QueueAvailability, "Available", StringComparison.OrdinalIgnoreCase);
    public string Label => Id == 4310 ? "LoL Classic" :
        new[] { Description, Name, ShortName }.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? $"Queue {Id}";
    public string Group => Category == "VersusAi" || Type?.Contains("BOT", StringComparison.OrdinalIgnoreCase) == true
        ? "Co-op vs AI" : Id switch
        {
            4310 => "LoL Classic",
            450 or 2400 => "ARAM",
            1700 or 1710 or 1740 or 1750 => "Arena",
            _ => GameSelectModeGroup switch
            {
                "kSummonersRift" => "Summoner’s Rift",
                "kARAM" => "ARAM",
                "kJade" => "LoL Classic",
                "kTeamfightTactics" => "TFT",
                _ => "Other"
            }
        };
}

public record LobbyConfig(int QueueId, bool ShowPositionSelector, bool ShowQuickPlaySlotSelection, bool IsCustom);
public record LobbyMember(long SummonerId, bool IsLeader, string? FirstPositionPreference, string? SecondPositionPreference);
public record LobbyPlayer(long SummonerId, string? SummonerName, bool IsLeader, int SummonerIconId = 0, bool IsBot = false, int TeamId = 0)
{
    public string Name => string.IsNullOrWhiteSpace(SummonerName) ? $"#{SummonerId}" : SummonerName;
}
public record Lobby(string? PartyId, LobbyConfig GameConfig, LobbyMember LocalMember, bool CanStartActivity)
{
    public LobbyPlayer[] Members { get; init; } = [];
    public bool IsLeader => LocalMember.IsLeader;
    public bool Positions => GameConfig.ShowPositionSelector && !GameConfig.ShowQuickPlaySlotSelection;
    public bool CanSearch => LocalMember.IsLeader && CanStartActivity;
    public static bool ValidPositions(string? first, string? second) => first != second && IsRole(first) && IsRole(second);
    static bool IsRole(string? role) => role is "TOP" or "JUNGLE" or "MIDDLE" or "BOTTOM" or "UTILITY";
    // The lobby endpoint returns an empty summonerName; resolved Riot IDs are filled in by id.
    public Lobby WithNames(IReadOnlyDictionary<long, string> names) => this with
    {
        Members = Members.Select(m => string.IsNullOrWhiteSpace(m.SummonerName) && names.GetValueOrDefault(m.SummonerId) is { Length: > 0 } name
            ? m with { SummonerName = name } : m).ToArray()
    };
    // A copied Riot ID reads "Name#TAG"; the tag is optional when the name is unique.
    public static bool SplitRiotId(string? text, out string name, out string tag)
    {
        name = tag = "";
        var hash = text?.IndexOf('#') ?? -1;
        if (hash <= 0) return false;
        name = text![..hash].Trim();
        tag = text[(hash + 1)..].Trim();
        return name.Length > 0 && tag.Length > 0;
    }
}

public partial class LeagueClient
{
    const string LobbyPath = "lol-lobby/v2/lobby";
    const string SearchPath = LobbyPath + "/matchmaking/search";

    public async Task<PlayQueue[]> Queues(CancellationToken token) =>
        (await Read<PlayQueue[]>("lol-game-queues/v1/queues", token))
            .Where(q => q is { Available: true }).DistinctBy(q => q.Id).OrderBy(q => q.Id).ToArray();

    public async Task<Lobby> CurrentLobby(CancellationToken token)
    {
        var lobby = await Read<Lobby>(LobbyPath, token);
        if (lobby.GameConfig is not { QueueId: > 0, IsCustom: false } || lobby.LocalMember is not { SummonerId: > 0 })
            throw new InvalidOperationException(Lang.T("Lobby.ManageInClient"));
        return lobby;
    }

    public async Task CreateLobby(int queueId, CancellationToken token)
    {
        if (!(await Queues(token)).Any(q => q.Id == queueId) || await Phase(token) != "None")
            throw new InvalidOperationException(Lang.T("Lobby.ModeChanged"));
        using var response = await http.PostAsJsonAsync(LobbyPath, new { queueId }, token);
        response.EnsureSuccessStatusCode();
    }

    async Task<Lobby> CheckLobby(Lobby shown, string phase, CancellationToken token)
    {
        var current = await CurrentLobby(token);
        if (current.PartyId != shown.PartyId || current.GameConfig.QueueId != shown.GameConfig.QueueId ||
            current.LocalMember.SummonerId != shown.LocalMember.SummonerId || await Phase(token) != phase)
            throw new InvalidOperationException(Lang.T("Lobby.LobbyChanged"));
        return current;
    }

    public async Task LeaveLobby(Lobby shown, CancellationToken token)
    {
        await CheckLobby(shown, "Lobby", token);
        using var response = await http.DeleteAsync(LobbyPath, token);
        response.EnsureSuccessStatusCode();
    }

    public async Task SetPositions(Lobby shown, string first, string second, CancellationToken token)
    {
        if (!Lobby.ValidPositions(first, second) || !shown.Positions || !(await CheckLobby(shown, "Lobby", token)).Positions)
            throw new InvalidOperationException(Lang.T("Lobby.TwoPositions"));
        using var response = await http.PutAsJsonAsync(LobbyPath + "/members/localMember/position-preferences",
            new { firstPreference = first, secondPreference = second }, token);
        response.EnsureSuccessStatusCode();
    }

    // Invite by Riot ID: the client resolves the name itself, RiftLive never talks to a Riot web API.
    public async Task Invite(Lobby shown, string name, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException(Lang.T("Lobby.NoPlayer"));
        if (!(await CheckLobby(shown, "Lobby", token)).IsLeader) throw new InvalidOperationException(Lang.T("Lobby.LeaderOnly"));
        using var lookup = await http.PostAsJsonAsync("lol-summoner/v2/summoners/names", new[] { name.Trim() }, token);
        lookup.EnsureSuccessStatusCode();
        var found = await lookup.Content.ReadFromJsonAsync<SummonerName[]>(token);
        if (found is not [{ SummonerId: > 0 } player]) throw new InvalidOperationException(Lang.T("Lobby.NoPlayer"));
        using var response = await http.PostAsJsonAsync(LobbyPath + "/invitations",
            new[] { new { toSummonerId = player.SummonerId, toSummonerName = player.DisplayName ?? name.Trim(), invitationType = "lobby" } }, token);
        response.EnsureSuccessStatusCode();
    }

    public Task Kick(Lobby shown, long summonerId, CancellationToken token) => Manage(shown, summonerId, "kick", token);

    public Task Promote(Lobby shown, long summonerId, CancellationToken token) => Manage(shown, summonerId, "promote", token);

    async Task Manage(Lobby shown, long summonerId, string action, CancellationToken token)
    {
        var current = await CheckLobby(shown, "Lobby", token);
        if (!current.IsLeader || current.LocalMember.SummonerId == summonerId)
            throw new InvalidOperationException(Lang.T("Lobby.LeaderOnly"));
        using var response = await http.PostAsJsonAsync($"{LobbyPath}/members/{summonerId}/{action}", new { }, token);
        response.EnsureSuccessStatusCode();
    }

    record SummonerName(long SummonerId, string? DisplayName, string? GameName = null, string? TagLine = null)
    {
        public string? RiotId => !string.IsNullOrWhiteSpace(GameName)
            ? (string.IsNullOrWhiteSpace(TagLine) ? GameName : $"{GameName}#{TagLine}") : DisplayName;
    }

    public async Task<string?> RiotId(long summonerId, CancellationToken token)
    {
        var player = await Read<SummonerName>($"lol-summoner/v1/summoners/{summonerId}", token);
        return string.IsNullOrWhiteSpace(player.RiotId) ? null : player.RiotId;
    }

    public async Task FindMatch(Lobby shown, CancellationToken token)
    {
        var current = await CheckLobby(shown, "Lobby", token);
        if (!shown.CanSearch || !current.CanSearch || current.Positions && current.LocalMember != shown.LocalMember)
            throw new InvalidOperationException(Lang.T("Lobby.CheckPositions"));
        using var response = await http.PostAsJsonAsync(SearchPath, new { }, token);
        response.EnsureSuccessStatusCode();
    }

    public async Task CancelSearch(Lobby shown, CancellationToken token)
    {
        if (!shown.LocalMember.IsLeader || !(await CheckLobby(shown, "Matchmaking", token)).LocalMember.IsLeader)
            throw new InvalidOperationException(Lang.T("Lobby.LeaderOnly"));
        using var response = await http.DeleteAsync(SearchPath, token);
        response.EnsureSuccessStatusCode();
    }
}
