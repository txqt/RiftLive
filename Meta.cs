using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace RiftLive;

public record Standing(int Id, string Lane, int Tier, int Rank, double? Win, double? Pick)
{
    public GuideEntry Champion => Loadout.Champions[Id];
    public string Provider { get; init; } = "OP.GG";
    public string Grade { get; init; } = "T" + Tier;
    public string Title => $"#{Rank}   {Champion.Name}  ·  {Grade}";
    public string Detail => string.Join("   ", new[] { Meta.LaneLabel(Lane), Win is double w ? Lang.T("Meta.Wins", w.ToString("0.0")) : null,
        Pick is double p ? Lang.T("Meta.Picks", p.ToString("0.0")) : null }.Where(x => !string.IsNullOrEmpty(x)));
}

public record Recommendation(string Kind, string[] Items, int[] Spells, string Skills, string Stats, double? Win)
{
    public double? Pick { get; init; }
    public int Opponent { get; init; }
    public string Region { get; init; } = "";
    public DateTimeOffset? Played { get; init; }
    public int Participant { get; init; }
    public string MatchKey { get; init; } = "";
    public string Position { get; init; } = "";
    public string Patch { get; init; } = "";
    public bool Selectable => Items.Length > 0 || Spells.Length == 2;
    public string Description => Items.Length > 0 ? Loadout.Describe(Items) : Spells.Length > 0 ?
        string.Join(" + ", Spells.Select(s => Loadout.Spells[s])) : Skills;
    public IEnumerable<GuideEntry> Icons => Loadout.Icons(Items);
    public IEnumerable<GuideEntry> SpellIcons => Spells.Select(Loadout.Spell);
}

public record Advice(int Id, string Mode, string Patch, Recommendation[] Rows, int[] Perks, string[] Augments)
{
    public string Lane { get; init; } = "";
    public bool AutoEligible => !Meta.BotRift(Queue) && CanImport;
    public bool CanImport => Patch.Length > 0 && Mode switch
    {
        "ranked" => true,
        "aram" => Queue is 0 or 450 or 3220,
        "aram-mayhem" => Queue is 0 or 2400 or 2410 or 3270,
        _ => false
    };
    public string Provider { get; init; } = "OP.GG";
    public int Queue { get; init; }
    public string Source => $"{Provider}  ·  {Meta.Label(Mode)}  ·  {Patch}" + (Queue switch
    {
        _ when Meta.BotRift(Queue) => Lang.T("Meta.CoopSource"),
        480 => Lang.T("Meta.SwiftplaySource"),
        710 => Lang.T("Meta.Ranked5Source"),
        1750 => Lang.T("Meta.ArenaSource"),
        _ => ""
    });
    public int[] Spells => Rows.FirstOrDefault(x => x.Kind == "Spells")?.Spells ?? [];
    public PlayerBuild Build => Loadout.Suggested(Id, Rows.Where(r => r.Kind is "Start" or "Boots" or "Core" or "Build order" or "Completed").DistinctBy(r => r.Kind)
        .SelectMany(r => r.Items).ToArray(), Perks);
    public string Runes => Perks.Length == 9 ? Loadout.Describe(Perks.Take(6).Select(x => "r" + x)) : "";
}

// Read public pages as data only. Never share the LCU or Riot API client with these hosts.
public static partial class Meta
{
    static readonly HttpClient Web = new(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All,
        UseCookies = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 6_000_000 };
    static Meta()
    {
        Web.DefaultRequestHeaders.UserAgent.ParseAdd("RiftLive/1.0");
        Web.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US");
    }

    // Public pages change slowly and their hosts rate limit, so recent bodies stay in memory.
    static readonly Dictionary<string, (DateTime Until, string Body)> Pages = [];
    static readonly Queue<string> PageOrder = [];
    const int MaxPages = 32;
    public static TimeSpan PageLifetime = TimeSpan.FromMinutes(10);

    public static async Task<string> Fetch(string url, CancellationToken token, TimeSpan? ttl = null)
    {
        lock (Pages)
            if (Pages.TryGetValue(url, out var cached) && cached.Until > DateTime.UtcNow) return cached.Body;
        var body = await Web.GetStringAsync(url, token).ConfigureAwait(false);
        lock (Pages)
        {
            if (!Pages.ContainsKey(url)) PageOrder.Enqueue(url);
            Pages[url] = (DateTime.UtcNow + (ttl ?? PageLifetime), body);
            while (Pages.Count > MaxPages && PageOrder.Count > 0) Pages.Remove(PageOrder.Dequeue());
        }
        return body;
    }
    static readonly ConcurrentDictionary<string, (DateTime Until, Standing[] Data)> Rankings = [];
    static readonly ConcurrentDictionary<string, (DateTime Until, Advice Data)> Guides = [];
    public static string Label(string mode) => mode switch { "aram-mayhem" => Lang.T("Mode.AramMayhem"), "aram" => Lang.T("Mode.Aram"), "arena" => Lang.T("Mode.Arena"), "classic" => Lang.T("Mode.Classic"), "urf" => Lang.T("Mode.Urf"), "aram-mayhem-classic" => Lang.T("Mode.MayhemClassic"), _ => Lang.T("Mode.Ranked") };
    public static string? BotLabel(int queue) => queue switch
    {
        870 => Lang.T("Meta.BotIntro"),
        880 => Lang.T("Meta.BotBeginner"),
        890 => Lang.T("Meta.BotIntermediate"),
        _ => null
    };
    public static bool BotRift(int queue) => BotLabel(queue) != null;
    // One queue-name source for the live match, profile history and post-game rows.
    public static string QueueLabel(int queue, string? fallback = null) => BotLabel(queue) ?? queue switch
    {
        420 => Lang.T("Mode.SoloDuo"), 440 => Lang.T("Mode.Flex"), 400 => Lang.T("Mode.NormalDraft"),
        450 => Lang.T("Mode.Aram"), 2400 => Lang.T("Mode.AramMayhem"), 480 => Lang.T("Mode.Swiftplay"),
        490 => Lang.T("Mode.Quickplay"), 710 => Lang.T("Mode.Ranked5"), 1700 or 1710 or 1740 or 1750 => Lang.T("Mode.Arena"),
        4310 => Lang.T("Mode.Classic"), _ => fallback ?? Lang.T("Match.Match")
    };
    public static string? ModeFor(int queue) => queue switch
    {
        _ when BotRift(queue) => "ranked",
        2400 or 2410 or 3270 => "aram-mayhem", 450 or 3220 => "aram",
        400 or 420 or 430 or 440 or 480 or 490 or 710 => "ranked", 1700 or 1710 or 1740 or 1750 => "arena",
        3260 or 3262 or 4310 or 4320 => "classic", 2450 or 3280 => "aram-mayhem-classic",
        900 or 1900 or 740 or 741 => "urf", _ => null
    };
    // Lane tokens stay canonical for lookups; only the display is translated.
    public static string LaneLabel(string lane) => Lane(lane) switch
    {
        "top" => Lang.T("Play.Top"), "jungle" => Lang.T("Play.Jungle"), "mid" => Lang.T("Play.Mid"),
        "adc" => Lang.T("Play.Bot"), "support" => Lang.T("Play.Support"), _ => lane
    };

    public static string Lane(string? position) => position?.ToLowerInvariant() switch
    {
        "top" => "top", "middle" or "mid" => "mid", "jungle" => "jungle", "bottom" or "adc" => "adc",
        "utility" or "support" => "support", _ => ""
    };
    static string Key(int id) => Loadout.Champions[id].Id.ToLowerInvariant();
    static string Base(string mode) => mode switch { "ranked" or "classic" => "champions", "aram" or "aram-mayhem" or "arena" or "urf" or "aram-mayhem-classic" => "modes/" + mode,
        _ => throw new ArgumentOutOfRangeException(nameof(mode)) };
    public static string PathFor(int id, string mode, string lane) => $"{Base(mode)}/{Key(id)}/build" +
        (mode == "classic" ? "?type=classic" : mode == "ranked" && Lane(lane) != "" ? "/" + Lane(lane) : "");
    // Stats for one champion in one mode must never answer for another mode.
    public static string CacheKey(int id, string mode, string lane) => $"{mode}|{Key(id)}|{Lane(lane)}";
    static async Task<string> Page(string path, CancellationToken token, bool pro = false)
    {
        var url = (pro ? "https://esports.op.gg/" : "https://op.gg/lol/") + path;
        var html = await Fetch(url, token).ConfigureAwait(false);
        if (!pro && !html.Contains($"rel=\"canonical\" href=\"{url.Split('?')[0]}\"")) throw new FormatException();
        return Unescape(html);
    }

    // The pages embed their data as escaped JSON; the parsers read it unescaped.
    public static string Unescape(string html) => html.Replace("\\\"", "\"");

    static MatchCollection All(string html, string pattern) => Regex.Matches(html, pattern,
        RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    static string Grab(string html, string pattern) => All(html, pattern).FirstOrDefault()?.Groups[1].Value ?? "";
    static string Plain(string html) => WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(html, "<[^>]*>", " "), @"\s+", " ").Trim());
    static int Number(string value) => int.TryParse(value, out int n) ? n : 0;
    static double? Rate(string value) => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && n is >= 0 and <= 100 ? n : null;
    static IEnumerable<string> Rows(string table) => All(table, "<tr[ >].*?</tr>").Select(m => m.Value).Where(r => r.Contains("<td"));

    public static Standing[] ParseTiers(string html, string mode)
    {
        var data = new List<Standing>();
        var byKey = Loadout.Champions.ToDictionary(x => Key(x.Key), x => x.Key);
        foreach (System.Text.RegularExpressions.Match m in All(html, "\\{\"key\":\"([a-z0-9]+)\",\"name\":.{1,600}?\\}"))
        {
            if (!byKey.TryGetValue(m.Groups[1].Value, out int id)) continue;
            string Field(string key) => Grab(m.Value, $"\"{key}\":\"?([.0-9A-Z_]+)");
            string lane = Lane(Field("positionName"));
            if ((mode is "ranked" or "classic") != (lane != "")) continue;
            int rank = Number(Field("rank"));
            if (rank <= 0 || !int.TryParse(Field("tier"), out int tier)) continue;
            data.Add(new(id, lane, tier, rank, lane == "" ? Rate(Field("win_rate")) * 100 : Rate(Field("positionWinRate")),
                lane == "" ? Rate(Field("pick_rate")) * 100 : Rate(Field("positionPickRate"))));
        }
        if (data.Count == 0) throw new FormatException();
        return data.DistinctBy(x => (x.Id, x.Lane)).OrderBy(x => x.Rank).ToArray();
    }

    static async Task<T> FromSource<T>(string mode, bool preferOpgg, CancellationToken token, Func<bool, Task<T>> fetch)
    {
        if (mode != "aram-mayhem") return await fetch(false);
        bool blitzFirst = !preferOpgg;
        try { return await fetch(blitzFirst); }
        catch (Exception ex) when (AdviceView.Unavailable(ex) && !token.IsCancellationRequested)
        {
            return await fetch(!blitzFirst);
        }
    }

    public static Task<Standing[]> Tiers(string mode, CancellationToken token, bool preferOpgg = false) =>
        FromSource(mode, preferOpgg, token, async blitz =>
        {
            var key = blitz ? "blitz/" + mode : mode;
            if (Rankings.TryGetValue(key, out var old) && old.Until > DateTime.UtcNow) return old.Data;
            Standing[] rows;
            if (blitz)
            {
                rows = MayhemTiers(await Public("tierlist/aram-mayhem", token));
                if (rows.Length == 0) throw new FormatException();
            }
            else
            {
                var page = await Page(Base(mode) + (mode == "classic" ? "?type=classic" : ""), token);
                rows = await Task.Run(() => ParseTiers(page, mode), token);
            }
            Rankings[key] = (DateTime.UtcNow.AddMinutes(30), rows);
            return rows;
        });

    public static Advice Parse(string html, int id, string mode)
    {
        if (mode == "aram-mayhem" && !html.Contains("\"modeType\":\"aram_mayhem\"")) throw new FormatException();
        var rows = new List<Recommendation>();
        foreach (System.Text.RegularExpressions.Match table in All(html, "<table[ >].*?</table>"))
        {
            string kind = Grab(table.Value, "<caption[^>]*>([^<]+)</caption>").Replace(" Table", "") switch
            {
                "SummonerSpells" => "Spells", "SkillOrder" => "Skills", "Items" => "Start", "Boots" => "Boots", "Builds" or "Core builds" => "Core", "Starter items" => "Start", "Prism items" => "Prism", "Synergies" => "Duos", _ => ""
            };
            if (kind == "") continue;
            foreach (string row in Rows(table.Value))
            {
                string text = Plain(row);
                string stats = Grab(text, @"([\d.]+% [\d,]+ games [\d.]+%)");
                var pick = Rate(Grab(stats, @"^([\d.]+)%"));
                var win = Rate(Grab(stats, @"games ([\d.]+)%"));
                stats = stats.Replace("% ", "% · ").Replace("games ", "games · ");
                var items = All(row, @"/item/(\d+)\.png").Select(m => m.Groups[1].Value).Take(8).ToArray();
                var spells = All(row, "<img alt=\"([^\"]+)\"").Select(m => Loadout.Spells.FirstOrDefault(p =>
                    p.Value == m.Groups[1].Value || p.Key == 32 && m.Groups[1].Value == "Snowball").Key).ToArray();
                string skills = "";
                if (kind == "Duos")
                {
                    rows.Add(new(kind, [], [], text, "", null));
                    continue;
                }
                if (mode is "classic" or "arena" or "aram-mayhem-classic" && kind is "Core" or "Start" or "Boots" or "Prism")
                {
                    var names = All(row, "<img alt=\\\"([^\\\"]+)\\\"").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).ToArray();
                    if (names.Length > 0) rows.Add(new(kind, [], [], string.Join("  ·  ", names), stats, win) { Pick = pick });
                    continue;
                }
                if (kind == "Skills")
                {
                    var keys = All(text, @"\b[QWER]\b").Select(m => m.Value).ToArray();
                    if (keys.Length < 4) continue;
                    var order = keys.Skip(3).ToList();
                    // OP.GG often stops at 15. Complete only the forced standard 5/5/5/3 progression.
                    if (order.Count == 15 && order.Count(s => s == "R") == 2 && keys.Take(3).Distinct().Count() == 3 &&
                        keys.Take(2).All(k => order.Count(s => s == k) == 5) && order.Count(s => s == keys[2]) == 3)
                        order.AddRange(["R", keys[2], keys[2]]);
                    skills = string.Join(" › ", keys.Take(3)) + "   ·   " + Lang.T("Advice.SkillRange", order.Count) + "\n" + string.Join("  ", order);
                }
                else if (kind == "Spells") { if (spells.Length != 2 || spells.Contains(0) || spells[0] == spells[1]) continue; }
                else if (items.Length == 0) continue;
                rows.Add(new(kind, items, kind == "Spells" ? spells : [], skills, stats, win) { Pick = pick });
            }
        }
        if (rows.Count == 0) throw new FormatException();
        var perks = Grab(html, "\"selectedPerkIds\":\\[([0-9,]+)\\]").Split(',').Select(Number).ToArray();
        var augments = All(html, "<img alt=\"([^\"]+)\"[^>]{1,400}/(?:aram-)?augment/").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).Distinct().Take(16).ToArray();
        return new(id, mode, Grab(html, "<title>[^<]+?Patch ([0-9.]+)"), rows.ToArray(), perks.Length == 9 ? perks : [], augments);
    }

    static bool SelectedLane(string page, string lane) => Lane(lane) != "" &&
        page.Contains($"\"position\":\"{Lane(lane)}\",\"version\":\"");

    public static async Task<Advice> Get(int id, string mode, string lane, CancellationToken token)
    {
        string path = PathFor(id, mode, lane);
        var key = CacheKey(id, mode, lane);
        if (Guides.TryGetValue(key, out var old) && old.Until > DateTime.UtcNow) return old.Data;
        var page = await Page(path, token);
        if (mode == "ranked" && Lane(lane) != "" && !SelectedLane(page, lane)) throw new FormatException();
        var data = await Task.Run(() => Parse(page, id, mode), token);
        data = data with { Lane = Lane(lane) };
        Guides[key] = (DateTime.UtcNow.AddMinutes(20), data);
        return data;
    }

    public static async Task<Recommendation[]> Pro(int id, CancellationToken token)
    {
        var html = await Page("probuilds/champions/" + Key(id), token, true);
        return ParsePros(html, id);
    }

    public static Recommendation[] ParsePros(string html, int id)
    {
        var rows = new List<Recommendation>();
        foreach (System.Text.RegularExpressions.Match m in All(html, @"(?:""gameId"":""(?<game>[\w=-]+)"",""createdAt"":""[^""]+"",)?(?:""createdAtMs"":(?<played>\d{13}),""region"":""(?<region>[a-z0-9]{2,5})"",)?""metaVersion"":""([\d.]+)"".{0,100}?""result"":""(WIN|LOSE)"",""pro"":\{""playerId"":\d+,""nickname"":""([^""]+)"".{1,800}?""items"":\[([0-9,null]+)\].{0,600}?""opponent"":(null|\{[^}]+\})"))
        {
            if (Number(Grab(m.Value, @"""championId"":(\d+)")) != id) continue;
            var items = m.Groups[4].Value.Split(',').Where(x => Number(x) > 0).ToArray();
            var lane = Lane(Grab(m.Value, @"""position"":""([A-Z]+)"));
            int enemy = Number(Grab(m.Groups[5].Value, @"""championId"":(\d+)"));
            var spells = Grab(m.Value, @"""spells"":\[([\d,]+)\]").Split(',').Select(Number).Where(Loadout.Spells.ContainsKey).Distinct().ToArray();
            string keystone = Grab(m.Value, @"""keystoneId"":(\d+)");
            string stats = Grab(m.Value, @"""csPerMinute"":([\d.]+)");
            var region = m.Groups["region"].Value.ToUpperInvariant();
            DateTimeOffset? played = long.TryParse(m.Groups["played"].Value, out var ms) ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;
            string details = string.Join(" · ", new[] { m.Groups[2].Value, region, played?.LocalDateTime.ToString("yyyy-MM-dd HH:mm") ?? "", lane, m.Groups[1].Value,
                Loadout.Champions.TryGetValue(enemy, out var vs) ? "vs " + vs.Name : "",
                spells.Length == 1 ? Loadout.Spells[spells[0]] : "",
                GuidePane.Catalog.FirstOrDefault(e => e.Id == "r" + keystone)?.Name ?? "",
                stats == "" ? "" : stats + " CS/min" }.Where(s => s.Length > 0));
            if (items.Length > 0) rows.Add(new(m.Groups[3].Value, items, spells.Length == 2 ? spells : [], "", details, null)
                { Position = lane, Opponent = enemy, Patch = m.Groups[1].Value, Region = region, Played = played,
                    MatchKey = m.Groups["game"].Value, Participant = Number(Grab(m.Value, @"""participantId"":(\d+)")) });
        }
        return rows.ToArray();
    }

    public static async Task<string[]> Ladder(CancellationToken token)
    {
        var html = await Page("leaderboards/tier?region=vn", token);
        return Rows(html).Select(Plain).Where(x => x.Contains('%')).Take(150).ToArray();
    }
}
