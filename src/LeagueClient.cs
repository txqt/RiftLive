using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace RiftLive;

public record ReadyCheck(string State, string PlayerResponse, long? GameId, double? Timer = null, bool SuppressUx = false)
{
    public bool Pending => !SuppressUx && State == "InProgress" && PlayerResponse == "None";
    public bool SameInvitation(ReadyCheck other) => GameId == other.GameId &&
        (GameId is > 0 || Timer is >= 0 && other.Timer >= Timer);
}
public record DraftPlayer(int CellId, int ChampionId, int ChampionPickIntent, string? AssignedPosition, int Spell1Id, int Spell2Id, int SelectedSkinId = 0);
public record DraftAction(int Id, int ActorCellId, string Type, bool IsInProgress, bool Completed, int ChampionId);
public record DraftTimer(string Phase, long AdjustedTimeLeftInPhase);
public record DraftBans(int[]? MyTeamBans, int[]? TheirTeamBans);
public record BenchPick(int ChampionId, bool IsPriority);
public record Trade(int Id, int CellId, string State);
public record DraftSession(long GameId, int LocalPlayerCellId, DraftPlayer[] MyTeam, DraftPlayer[] TheirTeam,
    DraftAction[][] Actions, DraftTimer Timer, DraftBans? Bans, int QueueId = 0,
    bool AllowSubsetChampionPicks = false, bool BenchEnabled = false, BenchPick[]? BenchChampions = null,
    Trade[]? Trades = null, bool IsSpectating = false)
{
    public int[] Offers { get; init; } = [];
    public bool Subset => AllowSubsetChampionPicks || QueueId == 2400;
    public bool Locked => Me?.ChampionId > 0 && (Timer.Phase == "FINALIZATION" ||
        Actions.SelectMany(g => g).Any(a => a.ActorCellId == LocalPlayerCellId && a.Type == "pick" && a.Completed));
    public bool Choosing => Subset && !Locked;
    public string Mode => Queues.BotLabel(QueueId) ?? (Source == null ? Lang.T("Play.PhaseChampSelect") : Queues.Label(Source));
    public string? Source => Queues.ModeFor(QueueId);
    public bool OnBench(int id) => BenchEnabled && Locked && id > 0 && BenchChampions?.Any(b => b.ChampionId == id) == true;
    public Trade? Contract(int cell) => Locked && cell != LocalPlayerCellId && MyTeam.Any(p => p.CellId == cell && p.ChampionId > 0)
        ? Trades?.FirstOrDefault(t => t.CellId == cell && t.Id >= 0) : null;
    public DraftPlayer? Me => MyTeam.FirstOrDefault(p => p.CellId == LocalPlayerCellId);
    public DraftAction? Turn => Actions.SelectMany(group => group).FirstOrDefault(a =>
        a.IsInProgress && !a.Completed && a.ActorCellId == LocalPlayerCellId && a.Type is "pick" or "ban");
    public bool Active => !IsSpectating && GameId > 0 && Me != null && Timer.AdjustedTimeLeftInPhase > 0;
    public IEnumerable<int> Banned => (Bans?.MyTeamBans ?? []).Concat(Bans?.TheirTeamBans ?? [])
        .Concat(Actions.SelectMany(a => a).Where(a => a.Completed && a.Type == "ban").Select(a => a.ChampionId))
        .Where(id => id > 0).Distinct();
}

public partial class LeagueClient(HttpClient http)
{
    const string Select = "lol-champ-select/v1/";
    const string Ready = "lol-matchmaking/v1/ready-check";

    public static HttpClient LocalHttp(X509Certificate2 root)
    {
        // Trust Riot's Game Client CA only for this loopback client, not system-wide.
        return new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            SslOptions = new SslClientAuthenticationOptions
            {
                CertificateChainPolicy = new X509ChainPolicy
                {
                    TrustMode = X509ChainTrustMode.CustomRootTrust,
                    CustomTrustStore = { root },
                    RevocationMode = X509RevocationMode.NoCheck,
                    DisableCertificateDownloads = true
                }
            }
        }) { Timeout = TimeSpan.FromSeconds(3), MaxResponseContentBufferSize = 4 * 1024 * 1024 };
    }

    // Windows ERROR_FILE_CORRUPT (1392) and ERROR_DISK_CORRUPT (1393).
    public static bool CorruptStorage(Exception error) => error is IOException &&
        error.HResult is unchecked((int)0x80070570) or unchecked((int)0x80070571);

    public static string StorageWarning => Lang.T("League.StorageWarning");

    public static HttpClient Connect(X509Certificate2 root)
    {
        var folder = RiotSettings.LeagueFolder() ?? throw new IOException();
        using var file = new FileStream(Path.Combine(folder, "lockfile"), FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        if (file.Length > 1024) throw new IOException();
        using var reader = new StreamReader(file);
        var fields = reader.ReadToEnd().Trim().Split(':');
        if (fields.Length != 5 || fields[0] != "LeagueClient" || fields[4] != "https" ||
            !ushort.TryParse(fields[2], out var port) || port < 1024 || string.IsNullOrEmpty(fields[3]))
            throw new IOException();

        // Session credentials stay on this client; never reuse these headers for the web API.
        var connection = LocalHttp(root);
        connection.BaseAddress = new Uri($"https://127.0.0.1:{port}/");
        connection.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes("riot:" + fields[3])));
        return connection;
    }

    internal async Task<T> Read<T>(string path, CancellationToken token) where T : class =>
        await http.GetFromJsonAsync<T>(path, token) ?? throw new JsonException();

    record RegionLocale(string? Locale);

    public async Task<string?> GameLanguage(CancellationToken token)
    {
        var region = await Read<RegionLocale>("riotclient/region-locale", token);
        var language = region.Locale?.Split('_', '-')[0].ToLowerInvariant();
        return language is "en" or "vi" ? language : null;
    }

    public Task<string> Phase(CancellationToken token) => Read<string>("lol-gameflow/v1/gameflow-phase", token);
    public Task<ReadyCheck> GetReady(CancellationToken token) => Read<ReadyCheck>(Ready, token);

    // The post-game screens come from two plugins: the end-of-game ceremony and the stats block.
    public async Task SkipEndGame(string phase, CancellationToken token)
    {
        var path = phase switch
        {
            "PreEndOfGame" => "lol-pre-end-of-game/v1/skip-pre-end-of-game",
            "WaitingForStats" or "EndOfGame" => "lol-end-of-game/v1/state/dismiss-stats",
            _ => throw Changed()
        };
        if (await Phase(token) != phase) throw Changed();
        using var response = await http.PostAsync(path, null, token);
        response.EnsureSuccessStatusCode();
    }

    public async Task<DraftSession> Session(CancellationToken token)
    {
        var s = await Read<DraftSession>(Select + "session", token);
        if (s.MyTeam == null || s.TheirTeam == null || s.Actions == null || s.Timer == null ||
            s.MyTeam.Concat(s.TheirTeam).Any(p => p == null) || s.Actions.Any(g => g == null || g.Any(a => a == null)))
            throw new JsonException();
        if (s.BenchChampions?.Any(b => b == null) == true || s.Trades?.Any(t => t == null) == true) throw new JsonException();
        if (!s.Choosing || !s.Active) return s;
        try
        {
            var ids = await Read<int[]>("lol-lobby-team-builder/champ-select/v1/subset-champion-list", token);
            return s with { Offers = ids.Where(id => id > 0).Distinct().ToArray() };
        }
        catch (HttpRequestException) { return s; } // Never substitute the full pick pool for an unavailable subset.
    }

    public async Task Swap(DraftSession shown, int target, string action, CancellationToken token)
    {
        var current = await Refresh(shown, token);
        string path;
        if (action == "bench")
        {
            if (!shown.OnBench(target) || !current.OnBench(target)) throw Changed();
            path = $"bench/swap/{target}";
        }
        else
        {
            var trade = shown.Contract(target);
            if (trade == null || current.Contract(target) != trade ||
                shown.MyTeam.First(p => p.CellId == target).ChampionId != current.MyTeam.First(p => p.CellId == target).ChampionId ||
                (trade.State, action) is not (("AVAILABLE", "request") or ("RECEIVED", "accept" or "decline") or ("SENT", "cancel")))
                throw Changed();
            path = $"champion-swaps/{trade.Id}/{action}";
        }
        using var response = await http.PostAsync(Select + "session/" + path, null, token);
        response.EnsureSuccessStatusCode();
    }

    public async Task Respond(ReadyCheck displayed, bool accept, CancellationToken token)
    {
        if (!displayed.Pending || await Phase(token) != "ReadyCheck") throw Changed();
        var current = await GetReady(token);
        if (!current.Pending || !displayed.SameInvitation(current)) throw Changed();
        using var response = await http.PostAsync(Ready + (accept ? "/accept" : "/decline"), null, token);
        response.EnsureSuccessStatusCode();
    }

    static InvalidOperationException Changed() => new(Lang.T("League.ClientChanged"));

    public async Task<DraftSession> Refresh(DraftSession shown, CancellationToken token)
    {
        var latest = await Session(token);
        if (!shown.Active || !latest.Active || shown.GameId != latest.GameId || await Phase(token) != "ChampSelect" ||
            shown.QueueId != latest.QueueId || shown.Subset != latest.Subset || shown.Locked && !latest.Locked ||
            shown.Me?.AssignedPosition != latest.Me?.AssignedPosition ||
            shown.LocalPlayerCellId != latest.LocalPlayerCellId || shown.Me!.ChampionId != latest.Me!.ChampionId)
            throw Changed();
        return latest;
    }

    public async Task Choose(DraftSession shown, int champion, bool complete, CancellationToken token)
    {
        var turn = shown.Turn ?? throw Changed();
        if (champion <= 0 || turn.Type == "ban" && !complete) throw Changed();
        if (shown.Subset)
        {
            if (!shown.Choosing || !complete || turn.Type != "pick" || !shown.Offers.Contains(champion)) throw Changed();
            var live = await Refresh(shown, token);
            if (live.Turn != turn || !live.Choosing || !live.Offers.Contains(champion)) throw Changed();
            using var pick = await http.PatchAsJsonAsync(Select + $"session/actions/{turn.Id}",
                new { championId = champion, completed = true }, token);
            pick.EnsureSuccessStatusCode();
            return;
        }
        var pool = await Read<int[]>(Select + (turn.Type == "pick" ? "pickable" : "bannable") + "-champion-ids", token);
        if (!pool.Contains(champion)) throw new InvalidOperationException(Lang.T("League.ChampionUnavailable"));
        var current = await Refresh(shown, token);
        if (current.Turn != turn || current.Banned.Contains(champion)) throw Changed();
        if (complete && turn.Type == "pick" && turn.ChampionId != champion)
            throw new InvalidOperationException(Lang.T("League.HoverFirst"));
        using var response = await http.PatchAsJsonAsync(Select + $"session/actions/{turn.Id}",
            new { championId = champion, completed = complete }, token);
        response.EnsureSuccessStatusCode();
    }

    public async Task SetSpells(DraftSession shown, int first, int second, CancellationToken token)
    {
        if (first == second || !Loadout.Spells.ContainsKey(first) || !Loadout.Spells.ContainsKey(second)) throw new InvalidOperationException(Lang.T("League.ChooseTwoSpells"));
        var latest = await Refresh(shown, token);
        if (latest.Me!.Spell1Id != shown.Me!.Spell1Id || latest.Me.Spell2Id != shown.Me.Spell2Id) throw Changed();
        using var response = await http.PatchAsJsonAsync(Select + "session/my-selection",
            new { spell1Id = first, spell2Id = second }, token);
        response.EnsureSuccessStatusCode();
    }

    public Task<CarouselSkin[]> Skins(CancellationToken token) => Read<CarouselSkin[]>(Select + "skin-carousel-skins", token);

    public Task<byte[]> Asset(string path, CancellationToken token) => http.GetByteArrayAsync(path, token);

    public async Task SelectSkin(DraftSession shown, int skinId, CancellationToken token)
    {
        await Refresh(shown, token);
        using var response = await http.PatchAsJsonAsync(Select + "session/my-selection", new { selectedSkinId = skinId }, token);
        response.EnsureSuccessStatusCode();
    }

    public async Task CreatePage(DraftSession shown, PlayerBuild build, int[] shards, CancellationToken token)
    {
        if (shown.Source == "classic") throw new InvalidOperationException(Lang.T("League.ClassicRunes"));
        var page = Loadout.Page(shown, build, shards);
        await Refresh(shown, token);
        // POST creates a new page. Do not replace/delete an existing page, even when slots are full.
        using var response = await http.PostAsJsonAsync("lol-perks/v1/pages", page, token);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(Lang.T("League.PageNotCreated"));
    }
}
