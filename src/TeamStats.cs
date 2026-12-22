namespace RiftLive;

// Pure aggregation over finished games: damage shares, farm/damage pace and team damage estimates.
// It never fetches anything, so it can be built straight from fixture games in the checks.
public class TeamStats(IEnumerable<FinishedGame> source)
{
    readonly FinishedGame[] games = source.ToArray();

    IEnumerable<(Totals Stats, double Minutes)> Samples(int id, int queue) =>
        games.Where(g => g.QueueId == queue && g.GameDuration > 0)
            .SelectMany(g => g.Participants.Where(p => p.ChampionId == id)
                .Select(p => (p.Stats, g.GameDuration / 60.0)));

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
        var samples = games.Where(g => g.QueueId == queue && g.GameDuration > 0).SelectMany(g => g.Participants)
            .Where(p => p.ChampionId > 0 && ValidDamage(p.Stats)).ToLookup(p => p.ChampionId, p => p.Stats);
        var known = champions.Where(id => samples.Contains(id)).ToArray();
        if (known.Length != champions.Length)
            return Lang.T("Post.TeamDamageUnavailable", known.Length, champions.Length);
        double Mean(Func<Totals, int> part) => 100 * known.Sum(id => samples[id].Average(part)) /
            known.Sum(id => samples[id].Average(s => s.TotalDamageDealtToChampions));
        return Lang.T("Post.Estimate", known.Length, champions.Length, known.Distinct().Sum(id => samples[id].Count()), Mean(s => s.PhysicalDamageDealtToChampions).ToString("0"), Mean(s => s.MagicDamageDealtToChampions).ToString("0"), Mean(s => s.TrueDamageDealtToChampions).ToString("0"));
    }
}
