using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace RiftLive;

public static partial class Meta
{
    public static readonly string[] SpectateRegions = ["KR", "VN", "EUW", "NA", "EUNE", "JP", "BR", "OCE", "TW", "TR", "LAN", "LAS", "RU", "SEA", "ME"];

    public static string SpectateUrl(string region) => SpectateRegions.Contains(region)
        ? "https://op.gg/lol/spectate/live/pro-gamer?region=" + region.ToLowerInvariant() : throw new FormatException();

    public static async Task<string[]> LivePros(string region, CancellationToken token)
    {
        var html = await Fetch(SpectateUrl(region), token).ConfigureAwait(false);
        return ParseLivePros(html, region);
    }

    public static string[] ParseLivePros(string html, string region)
    {
        var games = new List<string>();
        foreach (var row in html.Split("href=\"/lol/summoners/", StringSplitOptions.None).Skip(1))
        {
            if (!row.StartsWith(region + "/", StringComparison.OrdinalIgnoreCase)) continue;
            var end = row.IndexOf(">Spectate</button>", StringComparison.Ordinal);
            if (end < 0 || end > 16000) continue;
            var card = row[..end].Replace("<!-- -->", "");
            var champion = WebUtility.HtmlDecode(Grab(card, "<img alt=\"([^\"]+)\"[^>]*?/champion/"));
            var detail = Plain(Grab(card, @">(\d+:\d{2}</span>.*?)</div></div><span\b"));
            if (champion != "" && detail.Length is > 8 and < 150) games.Add($"{champion}   ·   {detail}");
        }
        if (games.Count == 0 && !html.Contains(">There are currently no available games to spectate.<")) throw new FormatException();
        return games.ToArray();
    }

    public static async Task<Advice> Masters(int id, string lane, CancellationToken token)
    {
        if (Queues.Lane(lane) == "") throw new FormatException();
        var html = await Page(PathFor(id, "ranked", lane) + "?tier=master_plus", token).ConfigureAwait(false);
        if (!html.Contains("\"selectedValue\":\"master_plus\",\"metaTiers\":") || !SelectedLane(html, lane)) throw new FormatException();
        return Parse(html, id, "ranked") with { Lane = Queues.Lane(lane), Provider = "OP.GG · Master+" };
    }

    static int ChampionNumber(string name) => Loadout.Champions.FirstOrDefault(pair =>
        pair.Value.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || pair.Value.Id.Equals(name, StringComparison.OrdinalIgnoreCase)).Key;

    public static async Task<Recommendation[]> Tournaments(int id, CancellationToken token)
    {
        const string root = "https://gol.gg/champion/";
        var index = await Fetch(root + "list/season-ALL/split-ALL/tournament-ALL/", token).ConfigureAwait(false);
        var link = All(index, @"title='([^'<>]+(?:'[^'<>]+)?) stats' href='\./champion-stats/(\d+/season-S\d+/split-ALL/tournament-ALL/)'")
            .FirstOrDefault(m => ChampionNumber(WebUtility.HtmlDecode(m.Groups[1].Value)) == id);
        if (link == null) throw new FormatException();
        var html = await Fetch(root + "champion-matchlist/" + link.Groups[2].Value, token).ConfigureAwait(false);
        if (ChampionNumber(Plain(Grab(html, @"<title>(.*?) match list"))) != id) throw new FormatException();
        return ParseTournaments(html);
    }

    public static Recommendation[] ParseTournaments(string html)
    {
        var games = new List<Recommendation>();
        foreach (var row in Rows(html).Where(x => x.Contains("/game/stats/")))
        {
            var cells = All(row, @"<td\b[^>]*>(.*?)</td>").Select(m => m.Groups[1].Value).ToArray();
            if (cells.Length != 11 || !cells[10].Contains("/tournament/") || !cells[0].Contains("/player-stats/")) continue;
            var name = Plain(cells[0]);
            var date = Plain(cells[8]);
            var result = Plain(cells[1]) switch { "Victory" => Lang.T("Comp.Win"), "Defeat" => Lang.T("Comp.Lose"), _ => "" };
            var items = All(cells[6], @"alt='Item_(\d+)\s*'").Select(m => m.Groups[1].Value).Where(s => Number(s) > 0).Take(6).ToArray();
            var spells = All(cells[6], @"alt='Summoner_(\d+)\s*'").Select(m => Number(m.Groups[1].Value)).Where(Loadout.Spells.ContainsKey).Distinct().Take(2).ToArray();
            if (name == "" || result == "" || items.Length == 0 || !DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) continue;
            var opponent = WebUtility.HtmlDecode(Grab(cells[7], @"alt='([^']+)'"));
            var match = $"{result} · {date} · {Plain(cells[10])} · {Plain(cells[9])} · {Plain(cells[2])}";
            games.Add(new(name, items, spells.Length == 2 ? spells : [], "", match + (opponent == "" ? "" : " · " + Lang.T("Advice.Versus", opponent)), null)
                { Opponent = ChampionNumber(opponent) });
            if (games.Count == 50) break;
        }
        return games.ToArray();
    }

    static string OpggServer(string region)
    {
        if (!RiotApi.Regions.ContainsKey(region)) throw new ArgumentException(Lang.T("Riot.SelectServer"));
        return region switch { "KR" => "kr", "LA1" => "lan", "LA2" => "las", "OC1" => "oce", "EUN1" => "eune",
            _ => region.TrimEnd('1', '2').ToLowerInvariant() };
    }

    public static async Task<Recommendation[]> OneTricks(int id, string lane, string region, CancellationToken token)
    {
        if (Queues.Lane(lane) == "") throw new FormatException();
        var server = OpggServer(region);
        var otp = await Public($"champions/{Loadout.Champions[id].Id}/otp/{Queues.Lane(lane).ToUpperInvariant()}", token, id, lane).ConfigureAwait(false);
        var matches = await Page($"champions/{Key(id)}/masters-build/{Queues.Lane(lane)}?region={server}", token).ConfigureAwait(false);
        return ParseOneTricks(otp, matches, id, Queues.Lane(lane), region, server);
    }

    public static Recommendation[] ParseOneTricks(string otp, string matches, int id, string lane, string region, string server)
    {
        if (!SelectedLane(matches, lane) || !matches.Contains($"\"id\":\"headerFilterRegion\",\"selectedValue\":\"{server}\"")) return [];
        // Join public name and tag only in memory. Neither provider receives player IDs from the other.
        static string Account(string anchor)
        {
            var name = All(anchor.Replace("<!-- -->", ""), @"<span\b[^>]*>([^<>]+)</span>").Select(m => Plain(m.Groups[1].Value)).TakeLast(2).ToArray();
            return name.Length == 2 && name[0] != "" && name[1].StartsWith('#') && name[1].Length > 1 ? name[0] + name[1] : "";
        }
        var accounts = All(otp, @"href=""/lol/profile/([A-Z0-9]+)/[^""]+""[^>]*>(.*?)</a>")
            .Where(m => m.Groups[1].Value == region).Select(m => Account(m.Groups[2].Value)).Where(s => s != "").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rows = new List<Recommendation>();
        foreach (var block in matches.Split("border-l-[6px] border-[var(--game-item-color-500)]", StringSplitOptions.None).Skip(1))
        {
            var anchor = All(block, @"href=""/lol/summoners/([a-z0-9]+)/[^""]+""[^>]*>(.*?)</a>").FirstOrDefault();
            if (anchor == null || anchor.Groups[1].Value != server || !block.Contains(">Ranked Solo/Duo</span>")) continue;
            var account = Account(anchor.Groups[2].Value);
            if (!accounts.Contains(account)) continue;
            var portraits = All(block, @"/champion/(\w+)\.png").Take(2).ToArray();
            var champions = portraits.Select(m => ChampionNumber(m.Groups[1].Value)).ToArray();
            if (champions.Length != 2 || champions[0] != id || champions[1] == 0) continue;
            var player = block[..portraits[1].Index];
            var items = All(player, @"<li [^>]*>.*?</li>").Where(m => !m.Value.Contains("rounded-full"))
                .Select(m => Grab(m.Value, @"/item/(\d+)\.png")).Where(i => Number(i) > 0).Take(6).ToArray();
            var result = Grab(player, @">(Victory|Defeat)<");
            if (items.Length == 0 || result == "") continue;
            var age = Plain(Grab(player, @"Ranked Solo/Duo</span><span[^>]*>(.*?)</span>"));
            rows.Add(new(account, items, [], "", $"{(result == "Victory" ? Lang.T("Comp.Win") : Lang.T("Comp.Lose"))} · {region} · {Queues.LaneLabel(lane)} · {age} · {Lang.T("Advice.Versus", Loadout.Champions[champions[1]].Name)}", null)
                { Position = lane, Opponent = champions[1], Region = region });
        }
        return rows.ToArray();
    }
}
