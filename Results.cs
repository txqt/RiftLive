using System.Net;

namespace RiftLive;

public partial record Result
{
    public record Side(string Label, FinishedPlayer[] Players);
    public string CardScore => Me.Badge == "" ? "" : "Rift Live   ·   " + Me.Badge;
    public Side[] Sides => Game.Participants.GroupBy(Game.Squad)
        .OrderByDescending(g => g.Key > 0 && g.Key == Game.Squad(Me)).ThenBy(g => g.Key)
        .Select(g => new Side(g.Key == 0 ? Lang.T("Post.TeamUnavailable") : (g.Key == Game.Squad(Me) ? Lang.T("Post.YourTeam") : Lang.T("Post.Opponents")) +
            (g.First().Stats.PlayerSubteamId > 0 ? " · " + Lang.T("Post.TeamLabel", g.Key) : "") +
            (g.First().Stats.SubteamPlacement > 0 ? $" · #{g.First().Stats.SubteamPlacement}" : ""), g.ToArray())).ToArray();

    public static Result Create(FinishedGame game, FinishedPlayer me, string? live = null)
    {
        var players = game.Participants;
        // The weights are unchanged; the breakdown is what the badge tooltip shows.
        (double Score, string Detail) Rate(FinishedPlayer p)
        {
            var s = p.Stats;
            double Share(Func<Totals, int> metric) => (double)metric(s) / Math.Max(1, players.Max(x => metric(x.Stats)));
            int kills = players.Where(x => game.Squad(x) == game.Squad(p)).Sum(x => x.Stats.Kills);
            double kp = Math.Min(1, (s.Kills + s.Assists) / (double)Math.Max(1, kills));
            double damage = 35 * Share(x => x.TotalDamageDealtToChampions), participation = 30 * kp,
                survival = 20.0 / (1 + s.Deaths / 4.0), vision = 10 * Share(x => x.VisionScore), heal = 5 * Share(x => x.TotalHeal);
            return (damage + participation + survival + vision + heal,
                Lang.T("Post.ScoreBreakdown", damage, participation, survival, vision, heal));
        }
        var scored = players.GroupBy(p => p.ParticipantId).ToDictionary(group => group.Key, group => Rate(group.First()));
        double Score(FinishedPlayer p) => scored[p.ParticipantId].Score;
        var ranks = players.Length < 2 || players.Any(p => game.Squad(p) <= 0)
            ? [] : players.OrderByDescending(Score).ThenBy(p => p.ParticipantId).ToArray();
        var mvp = ranks.FirstOrDefault(p => p.Stats.Win == true) ?? ranks.FirstOrDefault();
        var svp = ranks.FirstOrDefault(p => p.Stats.Win != true);
        var rated = players.Select(p =>
        {
            int pos = Array.IndexOf(ranks, p) + 1;
            return p with { Place = pos, Rating = Score(p), Mvp = p == mvp, Svp = p == svp,
                RatingHint = scored[p.ParticipantId].Detail,
                Augments = string.Join(" · ", p.Stats.AugmentIds.Select(id => $"#{id}")) };
        }).ToArray();
        var self = rated.FirstOrDefault(p => p.ParticipantId == me.ParticipantId && p.ChampionId == me.ChampionId) ?? me;
        if (self.Timeline == null) self = self with { Timeline = me.Timeline };
        return new(game with { Participants = rated }, self) { LiveStats = live };
    }

    public Result NamedAugments(IReadOnlyDictionary<int, string> names)
    {
        FinishedPlayer Name(FinishedPlayer p) => p with
        {
            Augments = string.Join(" · ", p.Stats.AugmentIds.Select(id => names.GetValueOrDefault(id) ?? $"#{id}"))
        };
        return this with { Game = Game with { Participants = Game.Participants.Select(Name).ToArray() }, Me = Name(Me) };
    }
}

public static partial class Meta
{
    static readonly Dictionary<string, Dictionary<int, string>> names = [];
    public static async Task<Dictionary<int, string>> AugmentNames(int queue, CancellationToken token)
    {
        var path = Queues.ModeFor(queue) switch
        {
            "arena" => "arena-augments",
            "aram-mayhem" or "aram-mayhem-classic" => "aram-mayhem-augments",
            _ => null
        };
        if (path == null) return [];
        if (names.TryGetValue(path, out var cached)) return cached;
        var result = new Dictionary<int, string>();
        foreach (System.Text.RegularExpressions.Match m in All(await Public(path, token),
            @"class=""augment card-container[^""]*"" id=""(\d+)"">.{0,300}?<img [^>]*?alt=""([^""]{1,100})"""))
            result[Number(m.Groups[1].Value)] = WebUtility.HtmlDecode(m.Groups[2].Value);
        if (result.Count > 0) names[path] = result;
        return result;
    }
}

public static class Benchmarks
{
    public static string Compare(Result current, Result[] games, Dictionary<long, Dictionary<int, string>> ranks)
    {
        if (current.Game.GameDuration <= 0) return "";
        string? Solo(Result r, FinishedPlayer player)
        {
            var tier = ranks.GetValueOrDefault(r.Game.GameId)?.GetValueOrDefault(player.ChampionId);
            return tier != null && r.Game.Participants.Count(p => p.ChampionId == player.ChampionId) == 1 ? tier : null;
        }
        var samples = games.Where(r => r.Game.QueueId == current.Game.QueueId && r.Game.GameDuration > 0)
            .SelectMany(r => r.Game.Participants.Select(p => (Player: p, Minutes: r.Game.GameDuration / 60.0,
                Rank: Solo(r, p),
                Other: r.Game.GameId != current.Game.GameId))).ToArray();
        var lines = new List<string>();
        void Add(string label, Func<FinishedPlayer, bool> filter, string? solo = null)
        {
            var sample = samples.Where(x => filter(x.Player) && (solo == null ? x.Other :
                x.Rank == solo && (x.Other || x.Player.ParticipantId != current.Me.ParticipantId))).ToArray();
            if (sample.Length == 0) return;
            double Delta(Func<Totals, int> stat) => stat(current.Me.Stats) * 60.0 / current.Game.GameDuration -
                sample.Average(x => stat(x.Player.Stats) / x.Minutes);
            lines.Add(Lang.T("Post.BenchmarkLine", label, sample.Length,
                Delta(s => s.Score.CreepScore).ToString("+0.0;-0.0;0"),
                Delta(s => s.TotalDamageDealtToChampions).ToString("+0;-0;0"),
                Delta(s => s.GoldEarned).ToString("+0;-0;0")));
        }
        Add(current.Me.Champion?.Name ?? Lang.T("Post.SameChampion"), p => p.ChampionId == current.Me.ChampionId);
        var tier = Solo(current, current.Me);
        if (tier != null) Add(Lang.T("Post.SoloTier", tier), _ => true, tier);
        var rank = current.Me.HighestAchievedSeasonTier;
        if (!string.IsNullOrWhiteSpace(rank) && rank is not ("NONE" or "UNRANKED"))
            Add(Lang.T("Post.PeakTier", rank), p => p.HighestAchievedSeasonTier == rank);
        if (lines.Count == 0) Add(Lang.T("Post.SameQueue"), _ => true);
        return lines.Count == 0 ? Lang.T("Post.NoLocalMatches") : Lang.T("Post.BenchmarkHeader") + "\n" + string.Join("\n", lines);
    }
}
