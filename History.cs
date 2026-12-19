using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RiftLive;

public record Totals(bool? Win, int Kills, int Deaths, int Assists, int GoldEarned, int TotalMinionsKilled,
    int NeutralMinionsKilled, int TotalDamageDealtToChampions, int PhysicalDamageDealtToChampions,
    int MagicDamageDealtToChampions, int TrueDamageDealtToChampions, int TotalDamageTaken,
    int LargestCriticalStrike, int TotalHeal, int VisionScore, int Item0, int Item1, int Item2, int Item3, int Item4, int Item5, int Item6)
{
    public int? WardsPlaced { get; init; }
    public int? WardsKilled { get; init; }
    public int? VisionWardsBoughtInGame { get; init; }
    public int PlayerSubteamId { get; init; }
    public int SubteamPlacement { get; init; }
    public int PlayerAugment1 { get; init; }
    public int PlayerAugment2 { get; init; }
    public int PlayerAugment3 { get; init; }
    public int PlayerAugment4 { get; init; }
    public int PlayerAugment5 { get; init; }
    public int PlayerAugment6 { get; init; }
    public IEnumerable<int> AugmentIds => new[] { PlayerAugment1, PlayerAugment2, PlayerAugment3, PlayerAugment4, PlayerAugment5, PlayerAugment6 }.Where(i => i > 0);
    public Scores Score => new(Kills, Deaths, Assists, TotalMinionsKilled + NeutralMinionsKilled);
    public IEnumerable<int> ItemIds => new[] { Item0, Item1, Item2, Item3, Item4, Item5, Item6 }.Where(i => i > 0);
    public GuideEntry[] Items => Inventory(ItemIds);
    public static GuideEntry[] Inventory(IEnumerable<int> ids) => ids
        .Select(i => i == 220013 ? new GuideEntry("220013", "Items", "Poro-Snax", "Mayhem", [], [1, 144, 144]) :
            GuidePane.Catalog.FirstOrDefault(x => x.Kind == "Items" && x.Id == i.ToString())).OfType<GuideEntry>().ToArray();
    public string Damage => Lang.T("Post.DamageLine", PhysicalDamageDealtToChampions.ToString("N0"), MagicDamageDealtToChampions.ToString("N0"), TrueDamageDealtToChampions.ToString("N0"));
    public string Misc => Lang.T("Post.MiscLine", LargestCriticalStrike.ToString("N0"), TotalHeal.ToString("N0"), TotalDamageTaken.ToString("N0"), Deaths == 0 ? "—" : (TotalDamageTaken / Deaths).ToString("N0"), VisionScore);
}
public record PlayerTimeline(string? Lane, string? Role);
public record FinishedPlayer(int ParticipantId, int ChampionId, int TeamId, Totals Stats)
{
    public PlayerTimeline? Timeline { get; init; }
    public string? HighestAchievedSeasonTier { get; init; }
    public int Place { get; init; }
    public double Rating { get; init; }
    public bool Mvp { get; init; }
    public bool Svp { get; init; }
    // Computed, so the label follows the language setting after a switch.
    public string Badge => Place == 0 ? "" :
        (Mvp ? "MVP" : Svp ? "SVP" : "#" + Place) + " · " + Lang.T("Post.Points", Rating.ToString("0.#")) + " · " + Stats.Score.Ratio;
    public string Augments { get; init; } = "";
    public string BadgeKind => Badge.StartsWith("MVP", StringComparison.Ordinal) ? "MVP" :
        Badge.StartsWith("SVP", StringComparison.Ordinal) ? "SVP" : Badge == "" ? "" : "Rank";
    public string BadgeColor => Palette.Hex(BadgeKind switch { "MVP" => "Accent.Gold", "SVP" => "Accent.Silver", _ => "Accent.Neutral" });
    public string BadgeBackground => BadgeKind switch
    {
        "MVP" => Palette.Argb("Accent.Gold", 0x33), "SVP" => Palette.Argb("Accent.Silver", 0x33), _ => Palette.Hex("Surface.Badge")
    };
    public GuideEntry? Champion => Loadout.Champions.GetValueOrDefault(ChampionId);
    public string Name { get; init; } = "";
    // Why the badge says what it says; recomputed on load, so it is not written into history files.
    [JsonIgnore] public string RatingHint { get; init; } = "";
    public string CopyName => Name == "" ? Champion?.Name ?? "" : Name;
    public string CopyHint => Lang.T("Common.ClickToCopy", CopyName);
    public string Label => Name == "" ? Champion?.Name ?? "" : Name + "  ·  " + (Champion?.Name ?? "");
    public string Summary => Lang.T("Post.Summary", Stats.Score.Line, Stats.TotalDamageDealtToChampions.ToString("N0"), Stats.GoldEarned.ToString("N0"), Stats.Score.CreepScore);
}
public record FinishedGame(long GameId, int QueueId, string GameMode, long GameDuration, FinishedPlayer[] Participants)
{
    public long GameCreation { get; init; }
    public bool Valid => GameId > 0 && Participants is { Length: > 0 } && Participants.All(p => p?.Stats != null);
    public string Mode => Meta.QueueLabel(QueueId, GameMode);
    public bool Arena => GameMode == "CHERRY" || Meta.ModeFor(QueueId) == "arena";
    public int Squad(FinishedPlayer p) => Arena ? Math.Max(0, p.Stats.PlayerSubteamId) : p.TeamId;
    public string Clock => $"{GameDuration / 60}:{GameDuration % 60:00}";
}
public partial record Result(FinishedGame Game, FinishedPlayer Me)
{
    public string Title => Lang.T("Post.Title", Me.Stats.Win switch { true => Lang.T("Post.Victory"), false => Lang.T("Post.Defeat"), _ => Lang.T("Post.Unavailable") }, Game.Mode, Game.Clock, Me.Champion?.Name);
    public string Performance
    {
        get
        {
            if (Team.Count() < 2 || Game.Participants.Any(p => Game.Squad(p) <= 0)) return Me.Stats.Score.Ratio;
            int kills = Team.Sum(p => p.Stats.Kills);
            int damage = Team.Sum(p => p.Stats.TotalDamageDealtToChampions);
            static string Percent(int part, int all) => all > 0 ? $"{100.0 * part / all:0.0}%" : "—";
            return Lang.T("Post.TeamDamage", Percent(Me.Stats.TotalDamageDealtToChampions, damage), Percent(Me.Stats.Kills + Me.Stats.Assists, kills), Me.Stats.Score.Ratio);
        }
    }
    public string Share => $"{Title}\n{Me.Summary}\n{Me.Stats.Damage}";
    public IEnumerable<FinishedPlayer> Team => Game.Participants.Where(p => Game.Squad(Me) > 0 && Game.Squad(p) == Game.Squad(Me));
    public string? LiveStats { get; init; }
    // The stored snapshot is raw; the label is added when shown so it follows the language.
    public string LiveDisplay => LiveStats == null ? "" : Lang.T("Shell.LastLiveSample", LiveStats);
    public string Benchmark { get; init; } = "";
}

public class History(LeagueClient api)
{
    const string Path = "lol-match-history/v1/";
    record Listing(Page? Games);
    record Page(FinishedGame[]? Games);
    readonly Dictionary<long, FinishedGame> loaded = [];
    public Dictionary<long, Dictionary<int, string>> Ranks { get; } = [];
    public Dictionary<long, string> Snapshots { get; } = [];
    public SupportReport Support { get; } = new(api);
    public Result[] Games { get; private set; } = [];
    public static bool Missing(Exception ex) => ex is HttpRequestException or JsonException or OperationCanceledException or ObjectDisposedException;

    internal static async Task<FinishedGame[]> Recent(LeagueClient api, CancellationToken token)
    {
        var page = await api.Read<Listing>(Path + "products/lol/current-summoner/matches?begIndex=0&endIndex=12", token);
        return page.Games?.Games?.Where(g => g?.Valid == true && g.Participants.Length == 1 && g.GameMode != "TFT").DistinctBy(g => g.GameId).Take(12).ToArray() ?? [];
    }

    record Local(string? Puuid, string? SummonerName = null, string? GameName = null, string? TagLine = null)
    {
        public string? Name => !string.IsNullOrWhiteSpace(GameName)
            ? (string.IsNullOrWhiteSpace(TagLine) ? GameName : $"{GameName}#{TagLine}") : SummonerName;
    }
    record Identity(int ParticipantId, Local? Player);
    record Participants(Identity[]? ParticipantIdentities);
    static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    // Names live in participantIdentities, next to the participants of the same document.
    static FinishedGame Named(FinishedGame game, Identity[]? identities)
    {
        var names = (identities ?? []).Where(i => i is { ParticipantId: > 0 } && !string.IsNullOrWhiteSpace(i.Player?.Name))
            .ToDictionary(i => i.ParticipantId, i => i.Player!.Name!);
        return names.Count == 0 ? game : game with
        {
            Participants = game.Participants.Select(p => p with { Name = names.GetValueOrDefault(p.ParticipantId, "") }).ToArray()
        };
    }

    // League can publish the game detail before it appears on the current summoner's list.
    internal static async Task<Result?> Direct(LeagueClient api, long id, CancellationToken token)
    {
        try
        {
            using var doc = await api.Read<JsonDocument>(Path + "games/" + id, token);
            var game = doc.Deserialize<FinishedGame>(Web);
            if (game?.Valid != true || game.GameId != id || game.GameDuration <= 0 || game.GameMode == "TFT") return null;
            var identities = doc.Deserialize<Participants>(Web)?.ParticipantIdentities;
            if (identities == null) return null;
            var local = await api.Read<Local>("lol-summoner/v1/current-summoner", token);
            if (string.IsNullOrWhiteSpace(local.Puuid)) return null;
            var matches = identities.Where(i => i?.Player?.Puuid == local.Puuid).ToArray();
            if (matches.Length != 1 || matches[0].ParticipantId <= 0 ||
                game.Participants.DistinctBy(p => p.ParticipantId).Count() != game.Participants.Length) return null;
            var named = Named(game, identities);
            var me = named.Participants.FirstOrDefault(p => p.ParticipantId == matches[0].ParticipantId);
            return me?.Stats.Win == null || me.ChampionId <= 0 ? null : new(named, me);
        }
        catch (Exception ex) when (Missing(ex) && !token.IsCancellationRequested) { return null; }
    }

    public async Task Refresh(CancellationToken token, long endedGame = 0, long activeGame = 0)
    {
        FinishedGame[] games;
        Result? verified = null;
        try { games = await Recent(api, token); }
        catch (Exception ex) when (endedGame > 0 && Missing(ex) && !token.IsCancellationRequested)
        {
            verified = await Direct(api, endedGame, token);
            if (verified == null) throw;
            games = [];
        }
        if (endedGame > 0)
        {
            var ended = games.FirstOrDefault(g => g.GameId == endedGame);
            if (ended == null && (verified ?? await Direct(api, endedGame, token)) is { } direct)
            {
                loaded[endedGame] = direct.Game;
                ended = direct.Game with { Participants = [direct.Me] };
            }
            if (ended != null) games = games.Prepend(ended).DistinctBy(g => g.GameId).Take(12).ToArray();
        }
        foreach (var key in loaded.Keys.Except(games.Select(g => g.GameId)).ToArray()) loaded.Remove(key);
        foreach (var game in games)
        {
            token.ThrowIfCancellationRequested();
            if (!loaded.ContainsKey(game.GameId))
            {
                try
                {
                    using var doc = await api.Read<JsonDocument>(Path + "games/" + game.GameId, token);
                    var full = doc.Deserialize<FinishedGame>(Web);
                    var me = game.Participants[0];
                    if (full is { Valid: true } && full.GameId == game.GameId && full.QueueId == game.QueueId &&
                        full.Participants.DistinctBy(p => p.ParticipantId).Count() == full.Participants.Length &&
                        full.Participants.Any(p => p.ParticipantId == me.ParticipantId && p.ChampionId == me.ChampionId))
                        loaded[game.GameId] = Named(full, doc.Deserialize<Participants>(Web)?.ParticipantIdentities);
                }
                catch (Exception ex) when (Missing(ex) && !token.IsCancellationRequested) { }
            }
        }
        token.ThrowIfCancellationRequested();
        var keep = games.Select(g => g.GameId).Append(endedGame).Append(activeGame).ToArray();
        foreach (var key in Snapshots.Keys.Except(keep).ToArray()) Snapshots.Remove(key);
        Support.Retain(keep);
        Games = games.Select(g => Result.Create(loaded.GetValueOrDefault(g.GameId, g), g.Participants[0], Snapshots.GetValueOrDefault(g.GameId))).ToArray();
        foreach (var key in Ranks.Keys.Except(keep).ToArray()) Ranks.Remove(key);
        Games = Games.Select(r => r with { Benchmark = Benchmarks.Compare(r, Games, Ranks) }).ToArray();
    }

    IEnumerable<(Totals Stats, double Minutes)> Samples(int id, int queue) =>
        Games.Where(g => g.Game.QueueId == queue && g.Game.GameDuration > 0)
            .SelectMany(g => g.Game.Participants.Where(p => p.ChampionId == id)
                .Select(p => (p.Stats, g.Game.GameDuration / 60.0)));

    public string PlayerStats(int id, int queue)
    {
        var games = Samples(id, queue).ToArray();
        if (games.Length == 0) return "";
        var split = DamageSplit(games.Select(g => g.Stats));
        var pace = Lang.T("Post.LocalPace", games.Length, games.Average(p => p.Stats.Score.CreepScore / p.Minutes).ToString("0.0"), games.Average(p => p.Stats.TotalDamageDealtToChampions / p.Minutes).ToString("0"));
        return split == "" ? pace : split + " · " + pace;
    }

    public string DamageSplit(int id, int queue) => DamageSplit(Samples(id, queue).Select(g => g.Stats));

    static string DamageSplit(IEnumerable<Totals> stats)
    {
        var damage = stats.Where(ValidDamage).ToArray();
        double total = damage.Sum(g => (double)g.TotalDamageDealtToChampions);
        double Percent(Func<Totals, int> pick) => 100 * damage.Sum(g => (double)pick(g)) / total;
        return total == 0 ? "" : Lang.T("Post.LocalDamage", damage.Length, Percent(s => s.PhysicalDamageDealtToChampions).ToString("0"), Percent(s => s.MagicDamageDealtToChampions).ToString("0"), Percent(s => s.TrueDamageDealtToChampions).ToString("0"));
    }

    static bool ValidDamage(Totals s) => s.TotalDamageDealtToChampions > 0 && s.PhysicalDamageDealtToChampions >= 0 &&
        s.MagicDamageDealtToChampions >= 0 && s.TrueDamageDealtToChampions >= 0 &&
        (s.PhysicalDamageDealtToChampions > 0 || s.MagicDamageDealtToChampions > 0 || s.TrueDamageDealtToChampions > 0) &&
        Math.Abs((long)s.PhysicalDamageDealtToChampions + s.MagicDamageDealtToChampions + s.TrueDamageDealtToChampions - s.TotalDamageDealtToChampions) <= 3;

    public string Estimate(IEnumerable<int> ids, int queue)
    {
        var champions = ids.ToArray();
        if (champions.Length == 0) return "";
        var samples = Games.Where(g => g.Game.QueueId == queue && g.Game.GameDuration > 0).SelectMany(g => g.Game.Participants)
            .Where(p => p.ChampionId > 0 && ValidDamage(p.Stats)).ToLookup(p => p.ChampionId, p => p.Stats);
        var known = champions.Where(id => samples.Contains(id)).ToArray();
        if (known.Length != champions.Length)
            return Lang.T("Post.TeamDamageUnavailable", known.Length, champions.Length);
        double Mean(Func<Totals, int> part) => 100 * known.Sum(id => samples[id].Average(part)) /
            known.Sum(id => samples[id].Average(s => s.TotalDamageDealtToChampions));
        return Lang.T("Post.Estimate", known.Length, champions.Length, known.Distinct().Sum(id => samples[id].Count()), Mean(s => s.PhysicalDamageDealtToChampions).ToString("0"), Mean(s => s.MagicDamageDealtToChampions).ToString("0"), Mean(s => s.TrueDamageDealtToChampions).ToString("0"));
    }
}

public class Roster
{
    record Session(GameData? GameData);
    record GameData(long GameId, Queue? Queue, Member[]? TeamOne, Member[]? TeamTwo, Member[]? PlayerChampionSelections);
    record Queue(int Id);
    record Member(string? Puuid, int ChampionId, int PlayerSubteamId, int SubteamId);
    record Party(string? PartyId, Local[]? Members, Local? LocalMember);

    public static async Task<string[]> PartyIds(LeagueClient api, CancellationToken token)
    {
        var lobby = await api.Read<Party>("lol-lobby/v2/lobby", token);
        if (string.IsNullOrWhiteSpace(lobby.PartyId)) return [];
        var ids = lobby.Members?.Select(m => m?.Puuid).OfType<string>().Where(s => s.Length >= 16).Distinct().ToArray() ?? [];
        return ids.Length >= 2 && ids.Contains(lobby.LocalMember?.Puuid) ? ids : [];
    }
    record Local(string? Puuid);
    record Mastery(int ChampionId, int ChampionLevel);
    record Ranked(RankedQueue[]? Queues);
    record RankedQueue(string QueueType, string Tier, string Division, int Wins, int Losses);
    public int QueueId { get; private set; }
    public long GameId { get; private set; }
    public (string Label, int[] Ids)[] Teams { get; private set; } = [];
    public Dictionary<int, int> Squads { get; } = [];
    public Dictionary<int, string> Ranks { get; } = [];
    public int Mine { get; private set; }
    public Dictionary<int, string> Details { get; } = [];
    public string? PlayerDetail(Player player) => player.IsBot ? Lang.T("Live.Bot") : Details.GetValueOrDefault(player.ChampionId);
    public async Task Load(LeagueClient api, string[] party, CancellationToken token)
    {
        if (await api.Phase(token) != "InProgress") return;
        var game = (await api.Read<Session>("lol-gameflow/v1/session", token)).GameData;
        if (game == null || game.GameId <= 0) return;
        GameId = game.GameId;
        QueueId = game.Queue?.Id ?? 0;
        try
        {
            var local = await api.Read<Local>("lol-summoner/v1/current-summoner", token);
            if (!string.IsNullOrEmpty(local.Puuid))
                Mine = game.PlayerChampionSelections?.FirstOrDefault(s => s?.Puuid == local.Puuid)?.ChampionId ?? 0;
        }
        catch (Exception ex) when (History.Missing(ex)) { }
        if (QueueId == 3140)
        {
            // Practice gameflow can list unrelated opponents. Only Live Client knows the bots.
            Teams = [(Lang.T("Post.PracticeTool"), Mine > 0 ? [Mine] : [])];
            return;
        }
        int Champion(Member p) => (!string.IsNullOrEmpty(p.Puuid) ?
            game.PlayerChampionSelections?.FirstOrDefault(s => s?.Puuid == p.Puuid)?.ChampionId : null) ?? p.ChampionId;
        var blue = (game.TeamOne ?? []).OfType<Member>().ToArray();
        var red = (game.TeamTwo ?? []).OfType<Member>().ToArray();
        var allPlayers = blue.Concat(red).ToArray();
        static int Squad(Member p) => p.PlayerSubteamId > 0 ? p.PlayerSubteamId : p.SubteamId;
        bool arena = Meta.ModeFor(QueueId) == "arena";
        Teams = arena
            ? allPlayers.GroupBy(Squad)
                .Select(g => (g.Key > 0 ? Lang.T("Post.TeamLabel", g.Key) : Lang.T("Post.ArenaWaiting"), g.Select(Champion).ToArray())).ToArray()
            : [(Lang.T("Post.BlueTeam"), blue.Select(Champion).ToArray()), (Lang.T("Post.RedTeam"), red.Select(Champion).ToArray())];
        if (Meta.BotRift(QueueId))
            for (int i = 0; i < Teams.Length; i++)
                if (Teams[i].Ids.Length == 0) Teams[i].Label += Lang.T("History.WaitingBots");
        var unique = allPlayers.GroupBy(Champion).Where(g => g.Key > 0 && g.Count() == 1)
            .Select(g => g.First() with { ChampionId = g.Key }).ToArray();
        if (arena)
            foreach (var member in unique)
                if (Squad(member) > 0) Squads[member.ChampionId] = Squad(member);
        bool HasParty(IEnumerable<Member> side) => party.All(id => side.Any(p => p.Puuid == id));
        bool together = party.Length >= 2 && (arena
            ? allPlayers.GroupBy(Squad).Any(g => g.Key > 0 && HasParty(g))
            : HasParty(blue) || HasParty(red));
        var picks = unique.Where(p => p.Puuid is { Length: >= 16 and <= 120 } &&
            p.Puuid.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')).Take(24);
        foreach (var pick in picks)
        {
            token.ThrowIfCancellationRequested();
            var info = new List<string>();
            if (together && party.Contains(pick.Puuid)) info.Add(Lang.T(party.Length == 2 ? "Post.Duo" : "Post.Premade", party.Length));
            try
            {
                var all = await api.Read<Mastery[]>($"lol-champion-mastery/v1/{pick.Puuid}/champion-mastery", token);
                var level = all.FirstOrDefault(x => x?.ChampionId == pick.ChampionId);
                if (level != null) info.Add(Lang.T("Post.Mastery", level.ChampionLevel));
            }
            catch (Exception ex) when (History.Missing(ex)) { }
            try
            {
                var stats = await api.Read<Ranked>($"lol-ranked/v1/ranked-stats/{pick.Puuid}", token);
                var solo = stats.Queues?.FirstOrDefault(x => x?.QueueType == "RANKED_SOLO_5x5");
                if (!string.IsNullOrEmpty(solo?.Tier) && solo.Tier is not ("NONE" or "UNRANKED"))
                {
                    Ranks[pick.ChampionId] = solo.Tier;
                    info.Add(Lang.T("Post.LeagueSolo", solo.Tier, solo.Division, solo.Wins, solo.Losses) +
                        (solo.Wins + solo.Losses > 0 ? Lang.T("Post.WinRateSuffix", (100.0 * solo.Wins / (solo.Wins + solo.Losses)).ToString("0")) : ""));
                }
            }
            catch (Exception ex) when (History.Missing(ex)) { }
            Details[pick.ChampionId] = string.Join("  ·  ", info);
        }
    }
}
