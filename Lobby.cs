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
public record Lobby(string? PartyId, LobbyConfig GameConfig, LobbyMember LocalMember, bool CanStartActivity)
{
    public bool Positions => GameConfig.ShowPositionSelector && !GameConfig.ShowQuickPlaySlotSelection;
    public bool CanSearch => LocalMember.IsLeader && CanStartActivity;
    public static bool ValidPositions(string? first, string? second) => first != second && IsRole(first) && IsRole(second);
    static bool IsRole(string? role) => role is "TOP" or "JUNGLE" or "MIDDLE" or "BOTTOM" or "UTILITY";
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
            throw new InvalidOperationException("Manage this lobby in League Client.");
        return lobby;
    }

    public async Task CreateLobby(int queueId, CancellationToken token)
    {
        if (!(await Queues(token)).Any(q => q.Id == queueId) || await Phase(token) != "None")
            throw new InvalidOperationException("The mode or lobby changed. Check your selection.");
        using var response = await http.PostAsJsonAsync(LobbyPath, new { queueId }, token);
        response.EnsureSuccessStatusCode();
    }

    async Task<Lobby> CheckLobby(Lobby shown, string phase, CancellationToken token)
    {
        var current = await CurrentLobby(token);
        if (current.PartyId != shown.PartyId || current.GameConfig.QueueId != shown.GameConfig.QueueId ||
            current.LocalMember.SummonerId != shown.LocalMember.SummonerId || await Phase(token) != phase)
            throw new InvalidOperationException("Your lobby changed. Check it and try again.");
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
            throw new InvalidOperationException("Select two different positions for this lobby.");
        using var response = await http.PutAsJsonAsync(LobbyPath + "/members/localMember/position-preferences",
            new { firstPreference = first, secondPreference = second }, token);
        response.EnsureSuccessStatusCode();
    }

    public async Task FindMatch(Lobby shown, CancellationToken token)
    {
        var current = await CheckLobby(shown, "Lobby", token);
        if (!shown.CanSearch || !current.CanSearch || current.Positions && current.LocalMember != shown.LocalMember)
            throw new InvalidOperationException("Check your positions and lobby readiness in League Client.");
        using var response = await http.PostAsJsonAsync(SearchPath, new { }, token);
        response.EnsureSuccessStatusCode();
    }

    public async Task CancelSearch(Lobby shown, CancellationToken token)
    {
        if (!shown.LocalMember.IsLeader || !(await CheckLobby(shown, "Matchmaking", token)).LocalMember.IsLeader)
            throw new InvalidOperationException("Only the lobby leader can cancel the search.");
        using var response = await http.DeleteAsync(SearchPath, token);
        response.EnsureSuccessStatusCode();
    }
}
