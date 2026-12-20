using System.Text.Json;
using System.Text.Json.Serialization;

namespace RiftLive;

public static partial class Meta
{
    public record Playstyle(string Label, string Patch, Recommendation[] Rows);
    record Option(int Games, JsonElement ItemIds, int[]? SkillOrder, int[]? SummonerSpellIds);
    record StyleData([property: JsonPropertyName("champion_id")] int Champion,
        [property: JsonPropertyName("queue_id")] int Queue,
        [property: JsonPropertyName("individual_position")] string Position,
        [property: JsonPropertyName("match_up_champion_id")] string Matchup,
        [property: JsonPropertyName("name_tags")] string[] Tags,
        [property: JsonPropertyName("adjusted_win_rate")] double? Rate,
        string Patch, int Games, Option[] StartingItems, Option[] CoreItems, Option[] SummonerSpells, Option[] SkillOrders);

    public static async Task<Playstyle[]> Styles(Advice guide, CancellationToken token)
    {
        var lane = Queues.Lane(guide.Lane);
        var mode = guide.Mode switch
        {
            "ranked" when lane != "" => "build/" + lane,
            "aram" or "aram-mayhem" => guide.Mode,
            _ => ""
        };
        if (mode == "") return [];
        var path = $"champions/{Loadout.Champions[guide.Id].Id}/{mode}";
        var page = await Fetch("https://blitz.gg/lol/" + path, token).ConfigureAwait(false);
        return ParseStyles(page, guide);
    }

    public static Playstyle[] ParseStyles(string page, Advice guide)
    {
        var queue = guide.Queue > 0 ? guide.Queue : guide.Mode switch { "ranked" => 420, "aram" => 450, "aram-mayhem" => 2400, _ => 0 };
        if (queue == 0 || Queues.ModeFor(queue) != guide.Mode) return [];
        var results = new List<Playstyle>();
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        // Only read inert JSON embedded in this public page, never execute scripts or follow their URLs.
        foreach (System.Text.RegularExpressions.Match m in All(page, @"<script type=""application/json"" [^>]*champion_builds_tags[^>]*>(.*?)</script>"))
        {
            using var envelope = JsonDocument.Parse(m.Groups[1].Value);
            if (envelope.RootElement.ValueKind != JsonValueKind.Object || !envelope.RootElement.TryGetProperty("body", out var raw) || raw.ValueKind != JsonValueKind.String) continue;
            using var payload = JsonDocument.Parse(raw.GetString()!);
            if (payload.RootElement.ValueKind != JsonValueKind.Object || !payload.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) continue;
            foreach (var item in data.EnumerateArray())
            {
                var style = item.Deserialize<StyleData>(options);
                if (style == null || style.Queue != queue || style.Champion != guide.Id || style.Games < 1 || style.Matchup != "ALL" ||
                    style.Tags is not { Length: > 0 } || style.Patch != guide.Patch || style.Rate is not (>= 0 and <= 1) ||
                    (guide.Mode == "ranked" ? guide.Lane == "" || Queues.Lane(style.Position) != guide.Lane : style.Position != "ALL")) continue;
                static Option? Common(Option[]? rows) => rows?.Where(r => r?.Games > 0).MaxBy(r => r.Games);
                static string[] Items(Option? row) => row?.ItemIds.ValueKind switch
                {
                    JsonValueKind.String => row.ItemIds.GetString()!.Split(','),
                    JsonValueKind.Array => row.ItemIds.EnumerateArray().Select(i => i.ToString()).ToArray(),
                    _ => []
                };
                var core = Items(Common(style.CoreItems));
                var start = Items(Common(style.StartingItems));
                var pair = Common(style.SummonerSpells)?.SummonerSpellIds;
                var keys = Common(style.SkillOrders)?.SkillOrder;
                if (core.Length is < 1 or > 6 || start.Length > 8 || core.Concat(start).Any(i => Number(i) <= 0) ||
                    pair is not { Length: 2 } || pair[0] == pair[1] || !pair.All(Loadout.Spells.ContainsKey) ||
                    keys is not { Length: 18 } || keys.Any(k => k is < 1 or > 4)) continue;
                var rows = new List<Recommendation>();
                if (start.Length > 0) rows.Add(new("Start", start, [], "", "", null));
                rows.Add(new("Core", core, [], "", "", null));
                rows.Add(new("Spells", [], pair, "", "", null));
                rows.Add(new("Skills", [], [], Lang.T("Advice.SkillLevels") + "\n" + string.Join("  ", keys.Select(k => " QWER"[k])), "", null));
                results.Add(new($"{string.Join(" / ", style.Tags)} · {style.Rate:P0} · {style.Games:N0} {Lang.T("Advice.Games")}", style.Patch, rows.ToArray()));
            }
        }
        return results.ToArray();
    }
}
