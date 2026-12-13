namespace RiftLive;

public sealed class SupportReport(LeagueClient api)
{
    public record ItemEvent(string Type, long? Timestamp, int ParticipantId, int ItemId);
    record Frame(ItemEvent[]? Events);
    record Timeline(Frame[]? Frames);
    readonly Dictionary<(long Game, int Champion, int Item), int> observed = [];

    // Data Dragon 16.24: Support quest markers, World Atlas and its upgrades.
    static bool SupportItem(int id) => id is 1093 or 1203 or 1208 or 3865 or 3866 or 3867 or 3869 or 3870 or 3871 or 3876 or 3877;

    public void Observe(long game, int champion, Match match)
    {
        if (game <= 0 || champion <= 0 || match.Me?.ChampionId != champion || match.Seconds < 0) return;
        foreach (int item in match.MyItems.Where(SupportItem)) observed.TryAdd((game, champion, item), match.Seconds);
    }

    public void Retain(IEnumerable<long> games)
    {
        var keep = games.ToHashSet();
        foreach (var key in observed.Keys.Where(k => !keep.Contains(k.Game)).ToArray()) observed.Remove(key);
    }

    public bool Relevant(Result result) => result.Me.Timeline?.Role is "DUO_SUPPORT" or "SUPPORT" ||
        result.Me.Stats.ItemIds.Any(SupportItem) || observed.Keys.Any(k => k.Game == result.Game.GameId && k.Champion == result.Me.ChampionId);

    public async Task<string> Load(Result result, CancellationToken token)
    {
        if (result.Game.GameId <= 0 || !Relevant(result)) return "";
        try
        {
            var timeline = await api.Read<Timeline>($"lol-match-history/v1/game-timelines/{result.Game.GameId}", token);
            return Describe(result, (timeline.Frames ?? []).SelectMany(f => f?.Events ?? []));
        }
        catch (Exception ex) when (History.Missing(ex) && !token.IsCancellationRequested)
        {
            return Describe(result, []);
        }
    }

    public string Describe(Result result, IEnumerable<ItemEvent> events)
    {
        var game = result.Game;
        var player = result.Me;
        var times = new Dictionary<int, (long Seconds, string Label)>();
        foreach (var e in events.Where(e => e != null && e.ParticipantId == player.ParticipantId && e.ParticipantId > 0 &&
            e.Type is "ITEM_PURCHASED" or "ITEM_TRANSFORMED" && SupportItem(e.ItemId) && e.Timestamp is >= 0 && e.Timestamp / 1000 <= game.GameDuration)
            .OrderBy(e => e.Timestamp))
            times.TryAdd(e.ItemId, (e.Timestamp!.Value / 1000, e.Type == "ITEM_PURCHASED" ? "League purchase" : "League transformation"));
        foreach (var (key, seconds) in observed)
            if (key.Game == game.GameId && key.Champion == player.ChampionId && seconds <= game.GameDuration)
                times.TryAdd(key.Item, (seconds, "First seen live · not a purchase or quest time"));
        var lines = new List<string> { $"Support items   ·   Vision {player.Stats.VisionScore}   ·   Healing {player.Stats.TotalHeal:N0}" };
        var stats = player.Stats;
        if (stats.WardsPlaced >= 0 || stats.WardsKilled >= 0 || stats.VisionWardsBoughtInGame >= 0)
        {
            static string Count(int? n) => n is >= 0 ? n.Value.ToString() : "—";
            lines.Add($"Wards placed {Count(stats.WardsPlaced)}   ·   Cleared {Count(stats.WardsKilled)}   ·   Control wards bought {Count(stats.VisionWardsBoughtInGame)}");
        }
        static string Name(int item) => item switch
        {
            1093 => "Quest: Support",
            1203 => "Support Quest",
            1208 => "Support Quest Reward",
            _ => GuidePane.Catalog.FirstOrDefault(entry => entry.Kind == "Items" && entry.Id == item.ToString())?.Name ?? $"Item {item}"
        };
        foreach (var (item, time) in times.OrderBy(pair => pair.Value.Seconds))
            lines.Add($"{time.Seconds / 60:00}:{time.Seconds % 60:00}   {Name(item)}   ·   {time.Label}");
        foreach (int item in player.Stats.ItemIds.Where(SupportItem).Except(times.Keys))
            lines.Add($"{Name(item)}   ·   Final inventory, time unavailable");
        if (times.Count == 0 && !player.Stats.ItemIds.Any(SupportItem)) lines.Add("No item timestamps available for this match.");
        return string.Join("\n", lines);
    }
}
