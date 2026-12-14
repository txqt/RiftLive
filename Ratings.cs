namespace RiftLive;

// Ranks the players of one finished game: MVP on the winning side, SVP on the losing side, then #3, #4…
public static class Ratings
{
    public static Dictionary<int, string> Labels(FinishedGame game)
    {
        var players = game.Participants.Where(p => p?.Stats != null).DistinctBy(p => p.ParticipantId).ToArray();
        if (players.Length < 2) return [];
        var teams = players.GroupBy(game.Squad).ToDictionary(g => g.Key, g => g.ToArray());
        var score = players.ToDictionary(p => p.ParticipantId, p => Score(p, teams[game.Squad(p)]));
        int? Best(IEnumerable<FinishedPlayer> pool) => pool.OrderByDescending(p => score[p.ParticipantId])
            .Select(p => (int?)p.ParticipantId).FirstOrDefault();
        var labels = new Dictionary<int, string>();
        var mvp = Best(players.Where(p => p.Stats.Win == true)) ?? Best(players);
        var svp = Best(players.Where(p => p.Stats.Win != true));
        if (mvp != null) labels[mvp.Value] = "MVP";
        if (svp != null && svp != mvp) labels[svp.Value] = "SVP";
        foreach (var (player, index) in players.OrderByDescending(p => score[p.ParticipantId]).Select((p, i) => (p, i)))
            labels.TryAdd(player.ParticipantId, $"#{index + 1}");
        return labels;
    }

    // Shares of the team's damage, gold, farm and kill participation, weighted with KDA.
    public static double Score(FinishedPlayer player, FinishedPlayer[] team)
    {
        var stats = player.Stats;
        double Share(Func<Totals, int> value)
        {
            int all = team.Sum(p => value(p.Stats));
            return all > 0 ? (double)value(stats) / all : 0;
        }
        int kills = team.Sum(p => p.Stats.Kills);
        double participation = kills > 0 ? (stats.Kills + stats.Assists) / (double)kills : 0;
        return 3 * stats.Kills + 2 * stats.Assists - 1.5 * stats.Deaths
            + 8 * Share(x => x.TotalDamageDealtToChampions) + 4 * participation
            + 2 * Share(x => x.GoldEarned) + Share(x => x.TotalMinionsKilled + x.NeutralMinionsKilled);
    }
}
