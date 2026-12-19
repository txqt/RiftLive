namespace RiftLive;

// Short in-game tips built only from data RiftLive can read: the Live Client API and public build data.
public static class LiveTips
{
    static string? Name(string id) => GuidePane.Catalog.FirstOrDefault(entry => entry.Id == id)?.Name;

    static bool IsBoots(string? name) => name != null && (name.Contains("Boots") || name.Contains("Greaves") ||
        name.Contains("Shoes") || name.Contains("Treads") || name.Contains("Steelcaps"));

    public static (string Id, string Name)? NextItem(Advice? advice, int[] owned, Augment? chosen = null)
    {
        if (advice == null) return null;
        var have = Owned(owned.Select(id => id.ToString()));
        // One pair is enough: once upgraded boots are owned, no other boots are suggested.
        var upgradedBoots = have.Select(Name).Any(name => IsBoots(name) && name is not ("Boots" or "Boots of Speed"));
        // An augment that upgrades an item moves it in front of the rest of the build; stable sort keeps the rest.
        var priority = RequiredItems(chosen);
        var order = advice.Rows.SelectMany(row => row.Items)
            .OrderBy(id => priority.Contains(id) ? Array.IndexOf(priority, id) : priority.Length);
        foreach (var id in order)
        {
            if (string.IsNullOrWhiteSpace(id) || have.Contains(id)) continue;
            var name = Name(id);
            // Upgrading the owned boots is useful; a second pair is not.
            if (upgradedBoots && IsBoots(name)) continue;
            return (id, name ?? id);
        }
        return null;
    }

    // The items an augment's text names ("Upgrade Zhonya's: ... Zhonya's Hourglass ..."), longest first.
    public static string[] RequiredItems(Augment? augment, IEnumerable<GuideEntry>? catalog = null)
    {
        if (augment?.Description is not { Length: > 0 } text) return [];
        var items = (catalog ?? GuidePane.Catalog).Where(entry => entry.Kind == "Items")
            .GroupBy(entry => entry.Name).Select(group => (group.Key, group.First().Id)).ToArray();
        // A short name inside a longer one ("Bow" in "Recurve Bow") is the same item, not a second one.
        var found = items.Where(item => text.Contains(item.Key, StringComparison.OrdinalIgnoreCase))
            .Select(item => item.Key)
            .Where(name => !items.Any(other => other.Key.Length > name.Length && other.Key.Contains(name, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(name => name.Length).ToArray();
        return found.Select(name => items.First(item => item.Key == name).Id).Distinct().ToArray();
    }

    // Owned item ids, including every item they were built from or transformed out of, and every id the
    // same item has in another mode: an upgraded item consumes its base, so the build must not ask for
    // Manamune again once Muramana is owned.
    public static HashSet<string> Owned(IEnumerable<string> ids, IEnumerable<GuideEntry>? catalog = null)
    {
        var items = (catalog ?? GuidePane.Catalog).Where(entry => entry.Kind == "Items").ToArray();
        var nameOf = items.GroupBy(entry => entry.Id).ToDictionary(group => group.Key, group => group.First().Name);
        var idsOf = items.GroupBy(entry => entry.Name).ToDictionary(group => group.Key, group => group.Select(entry => entry.Id).ToArray());
        var consumed = new Dictionary<string, HashSet<string>>();
        void Edge(string upgraded, string baseName)
        {
            if (!idsOf.ContainsKey(upgraded) || !idsOf.ContainsKey(baseName)) return;
            if (!consumed.TryGetValue(upgraded, out var bases)) consumed[upgraded] = bases = [];
            bases.Add(baseName);
        }
        const string Transforms = "Transforms into ";
        foreach (var entry in items)
            foreach (var detail in entry.Details)
            {
                if (detail.Title == "Recipe")
                    foreach (var part in detail.Body.Split('+')) Edge(entry.Name, part.Trim());
                else if (detail.Title == "Builds into")
                    foreach (var part in detail.Body.Split(',')) Edge(part.Trim(), entry.Name);
                else if (detail.Body.IndexOf(Transforms, StringComparison.OrdinalIgnoreCase) is var at and >= 0)
                {
                    var rest = detail.Body[(at + Transforms.Length)..];
                    if (idsOf.Keys.Where(name => rest.StartsWith(name, StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(name => name.Length).FirstOrDefault() is { } target) Edge(target, entry.Name);
                }
            }
        var have = ids.ToHashSet();
        // The chain is followed by name, so the normal and ARAM ids of one item stay one item.
        var names = have.Select(id => nameOf.GetValueOrDefault(id)).OfType<string>().ToHashSet();
        var queue = new Queue<string>(names);
        while (queue.Count > 0)
            if (consumed.TryGetValue(queue.Dequeue(), out var bases))
                foreach (var name in bases)
                    if (names.Add(name)) queue.Enqueue(name);
        foreach (var name in names)
            if (idsOf.TryGetValue(name, out var all)) have.UnionWith(all);
        return have;
    }

    public static string EnemySummary(Match match)
    {
        var enemy = match.EnemyTeam;
        if (enemy == null) return "";
        var fed = enemy.Players.OrderByDescending(p => (p.Stats.Kills + p.Stats.Assists) / (double)Math.Max(1, p.Stats.Deaths)).First();
        var traits = enemy.Players.Select(p => Traits(p.ChampionId)).ToArray();
        int magic = traits.Count(t => t.Magic && !t.Physical), physical = traits.Count(t => t.Physical && !t.Magic);
        var healers = enemy.Players.Where((_, index) => traits[index].Heals).Select(p => p.Champion).Distinct().ToArray();
        var parts = new List<string> { Lang.T("Live.Fed", fed.Champion, fed.Stats.Kills, fed.Stats.Deaths, fed.Stats.Assists) };
        if (magic > 0 || physical > 0) parts.Add(Lang.T("Live.DamageMix", magic, physical));
        if (healers.Length > 0) parts.Add(Lang.T("Live.Healers", string.Join(", ", healers)));
        return Lang.T("Live.EnemyPrefix") + string.Join(" · ", parts);
    }

    static readonly Lru<int, (bool Magic, bool Physical, bool Heals, bool Tank)> TraitCache = new(256, 0, TimeSpan.FromMinutes(30));

    // Estimated from the champion's ability text in the bundled catalog, not from a stats source.
    public static (bool Magic, bool Physical, bool Heals, bool Tank) Traits(int championId)
    {
        if (TraitCache.TryGet(championId, out var cached)) return cached;
        var result = (false, false, false, false);
        if (Loadout.Champions.TryGetValue(championId, out var champion))
        {
            var text = string.Join(" ", champion.Details.Select(d => d.Body)).ToLowerInvariant();
            result = (text.Contains("magic damage"), text.Contains("physical damage"),
                text.Contains("heal") || text.Contains("restore"),
                text.Contains("armor") || text.Contains("magic resist") || text.Contains("shield"));
        }
        TraitCache.Set(championId, result);
        return result;
    }
}
