namespace RiftLive;

// Short in-game tips built only from data RiftLive can read: the Live Client API and public build data.
public static class LiveTips
{
    public static (string Id, string Name)? NextItem(Advice? advice, int[] owned)
    {
        if (advice == null) return null;
        var have = owned.Select(id => id.ToString()).ToHashSet();
        foreach (var id in advice.Rows.SelectMany(row => row.Items))
        {
            if (string.IsNullOrWhiteSpace(id) || have.Contains(id)) continue;
            return (id, GuidePane.Catalog.FirstOrDefault(x => x.Id == id)?.Name ?? id);
        }
        return null;
    }

    public static string EnemySummary(Match match)
    {
        var enemy = match.Teams.FirstOrDefault(t => t.Players.Length > 0 && !t.Players.Any(p => p.IsMe));
        if (enemy == null) return "";
        var fed = enemy.Players.OrderByDescending(p => (p.Stats.Kills + p.Stats.Assists) / (double)Math.Max(1, p.Stats.Deaths)).First();
        var traits = enemy.Players.Select(p => Traits(p.ChampionId)).ToArray();
        int magic = traits.Count(t => t.Magic && !t.Physical), physical = traits.Count(t => t.Physical && !t.Magic);
        var healers = enemy.Players.Where((_, index) => traits[index].Heals).Select(p => p.Champion).Distinct().ToArray();
        var parts = new List<string> { $"fed {fed.Champion} {fed.Stats.Kills}/{fed.Stats.Deaths}/{fed.Stats.Assists}" };
        if (magic > 0 || physical > 0) parts.Add($"{magic} phép / {physical} AD (ước lượng)");
        if (healers.Length > 0) parts.Add("heal: " + string.Join(", ", healers));
        return "Địch · " + string.Join(" · ", parts);
    }

    static readonly Dictionary<int, (bool Magic, bool Physical, bool Heals)> TraitCache = [];

    // Estimated from the champion's ability text in the bundled catalog, not from a stats source.
    public static (bool Magic, bool Physical, bool Heals) Traits(int championId)
    {
        if (TraitCache.TryGetValue(championId, out var cached)) return cached;
        var result = (false, false, false);
        if (Loadout.Champions.TryGetValue(championId, out var champion))
        {
            var text = string.Join(" ", champion.Details.Select(d => d.Body)).ToLowerInvariant();
            result = (text.Contains("magic damage"), text.Contains("physical damage"),
                text.Contains("heal") || text.Contains("restore"));
        }
        TraitCache[championId] = result;
        return result;
    }
}
