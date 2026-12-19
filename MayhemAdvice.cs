namespace RiftLive;

// In-match Mayhem hints. These are heuristics written by hand, not published statistics:
// no public source ranks Stat Shards, so each one only explains what it sees.
public static class MayhemAdvice
{
    // What an augment's own text says it gives; it only nudges the hints, never treated as data.
    public record Lean(bool Ap, bool Ad, bool Heal, bool Defense);

    public static Lean Of(Augment? augment)
    {
        var text = augment?.Description?.ToLowerInvariant() ?? "";
        return new Lean(text.Contains("ability power") || text.Contains("magic damage"),
            text.Contains("attack damage") || text.Contains("physical damage"),
            text.Contains("heal") || text.Contains("shield"),
            text.Contains("armor") || text.Contains("magic resist") || text.Contains("health"));
    }

    // The best of the shards the Stat Anvil offers, from the champion, the enemy team and the chosen augment.
    public static (string Shard, string Reason)? Anvil(int championId, Match match, Augment? chosen = null)
    {
        if (match.EnemyTeam is not { Players.Length: > 0 } enemy) return null;
        var me = LiveTips.Traits(championId);
        var traits = enemy.Players.Select(player => LiveTips.Traits(player.ChampionId)).ToArray();
        return Anvil(me.Magic, me.Physical, me.Heals,
            traits.Count(t => t.Magic && !t.Physical), traits.Count(t => t.Physical && !t.Magic), traits.Count(t => t.Tank),
            chosen == null ? null : Of(chosen));
    }

    public static (string Shard, string Reason)? Anvil(bool magic, bool physical, bool heals,
        int magicEnemies, int physicalEnemies, int tankEnemies, Lean? augment = null)
    {
        var scores = new Dictionary<string, (int Score, string Reason)>();
        void Add(string shard, int score, string reason) =>
            scores[shard] = scores.TryGetValue(shard, out var old) ? (old.Score + score, old.Reason) : (score, reason);
        // The chosen augment's own lean owns the reason line, so the player sees why the shard moved.
        void Boost(string shard, int score, string reason) =>
            scores[shard] = scores.TryGetValue(shard, out var old) ? (old.Score + score, reason) : (score, reason);

        if (magic && physical) Add("Might Shard", 12, Lang.T("Mayhem.Reason.Mixed"));
        else if (magic) Add("Ability Power Shard", 10, Lang.T("Mayhem.Reason.Magic"));
        else if (physical) Add("Attack Damage Shard", 10, Lang.T("Mayhem.Reason.Physical"));
        if (tankEnemies > 0)
        {
            if (magic) Add("Magic Penetration Shard", 8 + 2 * tankEnemies, Lang.T("Mayhem.Reason.Tanky", tankEnemies));
            if (physical) Add("Lethality Shard", 8 + 2 * tankEnemies, Lang.T("Mayhem.Reason.Tanky", tankEnemies));
        }
        if (heals) Add("Heal and Shield Power Shard", 7, Lang.T("Mayhem.Reason.Heal"));
        if (magicEnemies > physicalEnemies) Add("Magic Resist Shard", 3 + magicEnemies, Lang.T("Mayhem.Reason.MagicEnemies", magicEnemies));
        if (physicalEnemies > magicEnemies) Add("Armor Shard", 3 + physicalEnemies, Lang.T("Mayhem.Reason.PhysicalEnemies", physicalEnemies));
        if (augment != null)
        {
            if (augment.Ap)
            {
                Boost("Ability Power Shard", 12, Lang.T("Mayhem.Reason.AugmentAp"));
                if (tankEnemies > 0) Boost("Magic Penetration Shard", 12 + tankEnemies, Lang.T("Mayhem.Reason.AugmentAp"));
            }
            if (augment.Ad)
            {
                Boost("Attack Damage Shard", 12, Lang.T("Mayhem.Reason.AugmentAd"));
                if (tankEnemies > 0) Boost("Lethality Shard", 12 + tankEnemies, Lang.T("Mayhem.Reason.AugmentAd"));
            }
            if (augment.Heal) Boost("Heal and Shield Power Shard", 12, Lang.T("Mayhem.Reason.AugmentHeal"));
            if (augment.Defense)
            {
                if (magicEnemies > 0) Boost("Magic Resist Shard", 12, Lang.T("Mayhem.Reason.AugmentDefense"));
                if (physicalEnemies > 0) Boost("Armor Shard", 12, Lang.T("Mayhem.Reason.AugmentDefense"));
                if (magicEnemies == 0 && physicalEnemies == 0) Boost("Health Shard", 12, Lang.T("Mayhem.Reason.AugmentDefense"));
            }
        }

        if (scores.Count == 0) return null;
        var best = scores.OrderByDescending(pair => pair.Value.Score).ThenBy(pair => pair.Key).First();
        return (best.Key, best.Value.Reason);
    }

    // The 500g elixir: which one fits and when it is worth buying. Weights are hand-written, not measured.
    public static (string Elixir, string State, string Reason) Elixir(bool magic, bool physical, bool heals,
        int magicEnemies, int physicalEnemies, int level, int gold, int items, int seconds, int? drunkAt, Lean? augment = null)
    {
        var (elixir, reason) = augment?.Heal == true ? ("Elixir of Iron", Lang.T("Mayhem.Reason.AugmentHeal"))
            : augment?.Ap == true && !physical ? ("Elixir of Sorcery", Lang.T("Mayhem.Reason.AugmentAp"))
            : augment?.Ad == true && !magic ? ("Elixir of Wrath", Lang.T("Mayhem.Reason.AugmentAd"))
            : magic && !physical ? ("Elixir of Sorcery", Lang.T("Mayhem.Reason.Magic"))
            : physical && !magic ? ("Elixir of Wrath", Lang.T("Mayhem.Reason.Physical"))
            : heals || physicalEnemies > magicEnemies ? ("Elixir of Iron", Lang.T("Mayhem.Reason.Survive"))
            : ("Elixir of Sorcery", Lang.T("Mayhem.Reason.Safe"));
        var state = drunkAt is int at && seconds - at < 180 ? "ACTIVE"
            : level < 9 ? "BLOCKED"
            : gold < 500 || items < 2 ? "LATER"
            : "BUY NOW";
        var wait = state switch
        {
            "ACTIVE" => Lang.T("Mayhem.Reason.Active"),
            "BLOCKED" => Lang.T("Mayhem.Reason.WaitLevel"),
            "LATER" => gold < 500 ? Lang.T("Mayhem.Reason.WaitGold") : Lang.T("Mayhem.Reason.WaitItems"),
            _ => ""
        };
        return (elixir, state, wait == "" ? reason : $"{reason}, {wait}");
    }

    public static (string Elixir, string State, string Reason)? Elixir(int championId, Match match, int? drunkAt = null, Augment? chosen = null)
    {
        if (match.Me == null) return null;
        var me = LiveTips.Traits(championId);
        var traits = (match.EnemyTeam?.Players ?? []).Select(player => LiveTips.Traits(player.ChampionId)).ToArray();
        return Elixir(me.Magic, me.Physical, me.Heals,
            traits.Count(t => t.Magic && !t.Physical), traits.Count(t => t.Physical && !t.Magic),
            match.Me.Level, match.MyGold, match.MyItems.Length, match.Seconds, drunkAt, chosen == null ? null : Of(chosen));
    }

    public record PickRow(int Rank, Augment Augment, string Grade, double WinRate, bool Fits)
    {
        public string Line => Lang.T("Mayhem.PickLine", Rank, Augment.Label, Grade,
            (WinRate * 100).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture), Fits ? Lang.T("Mayhem.Fit") : "");
    }

    // The offered augments in the order to take them: best cached score first, with grade, win rate and kit fit.
    // Heuristic: the score is arammeta's ranking, the fit only compares the augment text with the kit.
    public static PickRow[] Pick(Augment[] offered, MayhemAugment[] pool, bool magic, bool physical) =>
        offered.Select(augment => (Augment: augment, Stat: pool.FirstOrDefault(stat => stat.Id == augment.Id)))
            .Where(row => row.Stat != null)
            .OrderByDescending(row => row.Stat!.Score)
            .Select((row, index) => new PickRow(index + 1, row.Augment, row.Stat!.Grade(pool), row.Stat.WinRate,
                Of(row.Augment).Ap && magic || Of(row.Augment).Ad && physical))
            .ToArray();

    // Six slots are full: the boots slot earns more as another item, unless these boots counter the enemy team.
    public static (bool Sell, string Reason) Boots(IEnumerable<string> items, bool magicEnemies, bool physicalEnemies)
    {
        var names = items.ToArray();
        if (names.Length < 6) return (false, Lang.T("Mayhem.Reason.NotFull"));
        var boots = names.FirstOrDefault(name => name.Contains("Boots") || name.Contains("Greaves") ||
            name.Contains("Shoes") || name.Contains("Treads") || name.Contains("Steelcaps"));
        if (boots == null) return (false, Lang.T("Mayhem.Reason.NoBoots"));
        if (boots == "Mercury's Treads" && magicEnemies) return (false, Lang.T("Mayhem.Reason.CounterMagic", boots));
        if (boots == "Plated Steelcaps" && physicalEnemies) return (false, Lang.T("Mayhem.Reason.CounterPhysical", boots));
        return (true, Lang.T("Mayhem.Reason.Sell", boots));
    }

    public static (bool Sell, string Reason)? Boots(Match match)
    {
        if (match.Me == null) return null;
        var names = match.MyItems.Select(id => GuidePane.Catalog.FirstOrDefault(entry => entry.Kind == "Items" && entry.Id == id.ToString())?.Name)
            .OfType<string>().ToArray();
        var traits = (match.EnemyTeam?.Players ?? []).Select(player => LiveTips.Traits(player.ChampionId)).ToArray();
        return Boots(names, traits.Any(t => t.Magic), traits.Any(t => t.Physical));
    }

    // The elixir is a consumable: the app never sees it in the inventory, only 500 gold leaving the purse,
    // so a 500 gold drop while it was recommended is taken as the drink time.
    // shortcut: inferred from gold, upgrade to the purchase event if the Live API exposes it.
    public sealed class ElixirClock
    {
        int? drunkAt, paid;

        public int? DrunkAt => drunkAt;

        public void Update(int seconds, int gold, string state)
        {
            if (drunkAt is int at && seconds - at >= 180) drunkAt = null;
            if (state == "BUY NOW") paid ??= gold;
            if (paid is int cost && gold <= cost - 500)
            {
                drunkAt = seconds;
                paid = null;
            }
        }
    }
}
