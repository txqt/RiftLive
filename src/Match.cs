using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RiftLive;

public record Identity(string? RiotId, string? RiotIdGameName, string? RiotIdTagLine, string? SummonerName)
{
    public string? FullId => !string.IsNullOrWhiteSpace(RiotId) ? RiotId :
        !string.IsNullOrWhiteSpace(RiotIdGameName) && !string.IsNullOrWhiteSpace(RiotIdTagLine)
            ? $"{RiotIdGameName}#{RiotIdTagLine}" : null;
    public string? Name => RiotIdGameName ?? FullId?.Split('#')[0] ?? SummonerName;
}

public record Scores(int Kills, int Deaths, int Assists, int CreepScore)
{
    public string Line => $"{Kills} / {Deaths} / {Assists}";
    public string Ratio => Deaths == 0 ? Lang.T("Match.PerfectKda") : $"{(Kills + Assists) / (double)Deaths:0.00} KDA";
}

public record Player(string Name, string Champion, int Level, Scores Stats, double Minutes,
                     ImageSource? Portrait, bool IsMe)
{
    public string Pace => Minutes > 0 ? (Stats.CreepScore / Minutes).ToString("0.0") : "—";
    public bool IsBot { get; init; }
    public string FullName { get; init; } = "";
    public string CopyName => FullName.Contains('#') ? FullName : Name;
    public string CopyHint => Lang.T("Common.ClickToCopy", CopyName);
    public string Detail { get; init; } = "";
    public int ChampionId { get; init; }
    public string Initial => Champion[..1];
}

public record Team(string Label, string Color, Player[] Players)
{
    public string Damage { get; init; } = "";
    public bool Assigned { get; init; } = true;
    public int Kills => Players.Sum(p => p.Stats.Kills);
    public string Totals => Assigned ? $"{Kills} / {Players.Sum(p => p.Stats.Deaths)} / {Players.Sum(p => p.Stats.Assists)}" : "—";
}

public record Match(int MapNumber, string Mode, string Clock, Team[] Teams, Player? Me, string Gold)
{
    // Map and defenses are computed, so they follow the language setting instead of the language at parse time.
    public string Map => MapNumber switch { 11 => Lang.T("Match.MapRift"), 12 => Lang.T("Match.MapAbyss"), 30 => Lang.T("Match.MapArena"), _ => Lang.T("Match.MapDefault") };
    public Team Blue => Teams[0];
    public Team Red => Teams.Length > 1 ? Teams[1] : new(Lang.T("Live.WaitingTeam"), Palette.Hex("Accent.Red"), []);
    // The team that is not the local player's; null while the roster has nobody on it.
    public Team? EnemyTeam => Teams.FirstOrDefault(team => team.Players.Length > 0 && !team.Players.Any(player => player.IsMe));
    public long GameId { get; init; }
    public bool Arena { get; init; }
    public int TeamKills => Teams.FirstOrDefault(t => t.Assigned && t.Players.Any(p => p.IsMe))?.Kills ?? 0;
    public int Involved => Me == null ? 0 : Me.Stats.Kills + Me.Stats.Assists;
    bool KnownKills => TeamKills > 0 && Involved <= TeamKills;
    public string Participation => KnownKills ? $"{100.0 * Involved / TeamKills:0}%" : "—";
    public string KillSummary => KnownKills ? Lang.T("Match.KillSummary", Involved, TeamKills) : Lang.T("Match.AwaitingTeamData");

    public int Seconds { get; init; }
    public int[] MyItems { get; init; } = [];
    public int MyGold { get; init; }
    public double MaxHealth { get; init; }
    public double? Armor { get; init; }
    public double? MagicResist { get; init; }
    public double? AbilityPower { get; init; }
    public string Defenses => MaxHealth > 0 && Armor is not null && MagicResist is not null
        ? Lang.T("Match.DefenseLine", $"{MaxHealth:N0}", $"{Armor:N0}", $"{MagicResist:N0}") +
            (AbilityPower is double ap ? $"   ·   AP {ap:N0}" : "")
        : "";
    record Attributes(double? MaxHealth, double? Armor, double? MagicResist, double? AbilityPower);
    record Active(string? RiotId, string? RiotIdGameName, string? RiotIdTagLine, string? SummonerName,
                  double? CurrentGold, Attributes? ChampionStats) : Identity(RiotId, RiotIdGameName, RiotIdTagLine, SummonerName);
    record Item(int ItemID);
    record Entry(string? RiotId, string? RiotIdGameName, string? RiotIdTagLine, string? SummonerName,
                 string Team, string ChampionName, string? RawChampionName, int Level, Scores Scores, int PlayerSubteamId, int SubteamId, JsonElement Items, bool IsBot)
        : Identity(RiotId, RiotIdGameName, RiotIdTagLine, SummonerName);
    record Game(string? GameMode, int MapNumber, double? GameTime);
    record Feed(Game? GameData, Active? ActivePlayer, Entry[]? AllPlayers);
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    static Entry? FindMe(Active? active, Entry[] players)
    {
        if (active == null) return null;
        static bool Same(string? a, string? b) =>
            !string.IsNullOrWhiteSpace(a) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        var matches = players.Where(p => Same(active.FullId, p.FullId)).ToArray();
        if (matches.Length == 0)
            matches = players.Where(p => (active.FullId == null || p.FullId == null)
                && (Same(active.SummonerName, p.SummonerName) || Same(active.Name, p.Name))).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    public static Match Parse(string json, IReadOnlyDictionary<int, int>? squads = null)
    {
        var feed = JsonSerializer.Deserialize<Feed>(json, Json);
        if (feed?.GameData is not { GameTime: double seconds } game || !double.IsFinite(seconds)
            || seconds > 86400 || feed.AllPlayers is not { Length: > 0 and <= 100 } entries)
            throw new JsonException(Lang.T("Match.Incomplete"));
        // Practice can report unnamed bot placeholders with an error instead of scores.
        if (game.GameMode == "PRACTICETOOL")
            entries = entries.Where(p => p?.IsBot != true || !string.IsNullOrWhiteSpace(p.ChampionName)
                || !string.IsNullOrWhiteSpace(p.RawChampionName)).ToArray();
        if (entries.Length == 0 || entries.Any(p => p?.Scores == null || string.IsNullOrWhiteSpace(p.ChampionName)
                || string.IsNullOrWhiteSpace(p.Team) && p.PlayerSubteamId <= 0 && p.SubteamId <= 0))
            throw new JsonException(Lang.T("Match.Incomplete"));
        bool arena = game.GameMode == "CHERRY" || game.MapNumber == 30 || entries.Any(p => p.PlayerSubteamId > 0 || p.SubteamId > 0);
        if (!arena && entries.Any(p => p.Team is not ("ORDER" or "CHAOS")))
            throw new NotSupportedException(Lang.T("Match.UnsupportedTeams"));

        seconds = Math.Max(0, seconds);
        var mine = FindMe(feed.ActivePlayer, entries);
        int Champion(Entry p) => Loadout.Champions.FirstOrDefault(c =>
            c.Value.Id.Equals(p.RawChampionName?.Split('_').Last(), StringComparison.OrdinalIgnoreCase)
            || c.Value.Name.Equals(p.ChampionName, StringComparison.OrdinalIgnoreCase)).Key;
        Player Row(Entry p) => new(p.Name ?? Lang.T("Common.UnknownPlayer"), p.ChampionName, p.Level, p.Scores,
            seconds / 60, Portraits.Get(p.RawChampionName, p.ChampionName), p == mine)
        {
            ChampionId = Champion(p), IsBot = p.IsBot, FullName = p.FullId ?? p.SummonerName ?? ""
        };
        Team[] teams;
        if (arena)
        {
            var repeated = squads == null ? [] : entries.GroupBy(Champion).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
            string Group(Entry p)
            {
                int id = p.PlayerSubteamId > 0 ? p.PlayerSubteamId : p.SubteamId;
                if (id > 0) return Lang.T("Post.TeamLabel", id);
                if (p.Team is not ("ORDER" or "CHAOS")) return p.Team;
                int champion = Champion(p);
                return champion > 0 && !repeated.Contains(champion) && squads != null && squads.TryGetValue(champion, out int team) && team > 0
                    ? Lang.T("Post.TeamLabel", team) : Lang.T("Match.Unassigned");
            }
            var groups = entries.ToLookup(Group);
            bool complete = !groups.Contains("Unassigned");
            teams = groups.OrderByDescending(g => g.Contains(mine!))
                .Select(g => new Team(g.Key == "Unassigned" ? Lang.T("Match.ArenaTeamsUnavailable") : g.Key,
                    g.Contains(mine!) ? Palette.Hex("Accent.Teal") : Palette.Hex("Accent.Blue"), g.Select(Row).ToArray()) { Assigned = complete }).ToArray();
        }
        else teams = [
            new(Lang.T("Post.BlueTeam"), Palette.Hex("Accent.Blue"), entries.Where(p => p.Team == "ORDER").Select(Row).ToArray()),
            new(Lang.T("Post.RedTeam"), Palette.Hex("Accent.Red"), entries.Where(p => p.Team == "CHAOS").Select(Row).ToArray())
        ];
        var mode = game.GameMode switch { "CLASSIC" => Lang.T("Mode.ClassicShort"), "KIWI" => Lang.T("Mode.AramMayhem"), null or "" => Lang.T("Match.Match"), _ => game.GameMode };
        var defense = feed.ActivePlayer?.ChampionStats;
        return new(game.MapNumber, mode, $"{(int)seconds / 60:00}:{(int)seconds % 60:00}", teams,
            teams.SelectMany(t => t.Players).FirstOrDefault(p => p.IsMe),
            feed.ActivePlayer?.CurrentGold is double gold && double.IsFinite(gold) ? Math.Floor(gold).ToString("N0") : "—")
        {
            Arena = arena,
            Seconds = (int)seconds,
            MyGold = feed.ActivePlayer?.CurrentGold is double money && double.IsFinite(money) ? (int)money : 0,
            MyItems = mine?.Items.ValueKind == JsonValueKind.Array
                ? mine.Items.Deserialize<Item[]>(Json)?.OfType<Item>().Select(i => i.ItemID).ToArray() ?? [] : [],
            MaxHealth = mine != null ? defense?.MaxHealth ?? 0 : 0,
            Armor = mine != null ? defense?.Armor : null,
            MagicResist = mine != null ? defense?.MagicResist : null,
            AbilityPower = mine != null ? defense?.AbilityPower : null
        };
    }
}

static class Portraits
{
    // Data Dragon 16.24.1: sprite number, x, y (48 px squares).
    static readonly Dictionary<string, BitmapSource> Images = Load();

    static Dictionary<string, BitmapSource> Load()
    {
        var result = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);
        var index = JsonSerializer.Deserialize<Dictionary<string, int[]>>(App.Read("Portraits/index.json"))!;
        var sheets = Enumerable.Range(0, 6).Select(i =>
            new BitmapImage(new Uri($"pack://application:,,,/RiftLive;component/Portraits/champion{i}.png")))
            .Append(new BitmapImage(new Uri("pack://application:,,,/RiftLive;component/Portraits/loadout.png"))).ToArray();
        foreach (var (id, pos) in index)
            result[id] = new CroppedBitmap(sheets[pos[0]], new System.Windows.Int32Rect(pos[1], pos[2], 48, 48));
        return result;
    }

    public static ImageSource? Get(string? raw, string name)
    {
        var id = raw?.Split('_').Last() ?? "";
        return Images.GetValueOrDefault(id) ?? Images.GetValueOrDefault(string.Concat(name.Where(char.IsLetterOrDigit)));
    }
}
