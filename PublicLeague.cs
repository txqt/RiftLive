using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hit = System.Text.RegularExpressions.Match;

namespace RiftLive;

public record ListingRow(string Name, string Detail, string? Article = null, int MasteryId = 0, int Max = 0, int Requires = 0)
{
    public GuideEntry[] Champions { get; init; } = [];
    public string Group => MasteryId > 0 ? (MasteryId / 100) switch { 5 => "Offense", 6 => "Defense", _ => "Utility" }
        : Name.Replace("Minor ", "").Split(' ')[0];
    public int Tier => MasteryId / 10 % 10;
}

public static partial class Meta
{
    public static readonly Dictionary<string, string> Sections = new()
    {
        ["Ranked · Champion stats"] = "champions/overview", ["Mastery stats"] = "champions/champion-mastery",
        ["Synergies"] = "champions/synergies", ["ARAM stats"] = "champions/aram", ["URF stats"] = "champions/urf",
        ["Arena stats"] = "champions/arena", ["Arena 3v3"] = "champions/arena-trios",
        ["Mayhem · Augments"] = "aram-mayhem-augments", ["Arena · Augments"] = "arena-augments",
        ["Classic · Items"] = "league-classic/items", ["Classic · Runes"] = "league-classic/runes",
        ["Classic · Masteries"] = "league-classic/masteries", ["Articles"] = "articles", ["News"] = "news", ["Guides"] = "guides",
        ["New Dawn"] = "new-dawn", ["Mayhem · Update"] = "aram-mayhem-update"
    };
    // Sidebar labels follow the language; the English section name stays the lookup key.
    // Mastery groups come from the page in English; only the display is translated.
    public static string MasteryGroup(string group) => group switch
    {
        "Offense" => Lang.T("Mastery.Offense"), "Defense" => Lang.T("Mastery.Defense"),
        "Utility" => Lang.T("Mastery.Utility"), _ => group
    };

    public static string SectionKey(string section) => section switch
    {
        "Ranked · Champion stats" => "Section.ChampionStats", "Mastery stats" => "Section.Mastery",
        "Synergies" => "Section.Synergies", "ARAM stats" => "Section.Aram", "URF stats" => "Section.Urf",
        "Arena stats" => "Section.Arena", "Arena 3v3" => "Section.ArenaTrio", "Mayhem · Augments" => "Section.MayhemAugments",
        "Arena · Augments" => "Section.ArenaAugments", "Classic · Items" => "Section.ClassicItems",
        "Classic · Runes" => "Section.ClassicRunes", "Classic · Masteries" => "Section.ClassicMasteries",
        "Articles" => "Section.Articles", "News" => "Section.News", "Guides" => "Section.Guides",
        "New Dawn" => "Section.NewDawn", "Mayhem · Update" => "Section.MayhemUpdate", _ => section
    };
    static async Task<string> Public(string path, CancellationToken token, int otpChampion = 0, string role = "")
    {
        var html = await Fetch("https://blitz.gg/lol/" + path, token).ConfigureAwait(false);
        if (otpChampion > 0 && !MatchesOtpRole(html, otpChampion, role)) throw new FormatException();
        return Regex.Replace(html, "<script\\b.*?</script>|<style\\b.*?</style>|<!--.*?-->", "", RegexOptions.Singleline, TimeSpan.FromSeconds(2));
    }

    public static bool MatchesOtpRole(string html, int id, string role)
    {
        var body = Grab(html, @"<script type=""application/json"" [^>]*?/otp_players\?[^>]*>(.*?)</script>");
        if (body == "" || Queues.Lane(role) == "") return false;
        using var envelope = JsonDocument.Parse(body);
        if (envelope.RootElement.ValueKind != JsonValueKind.Object || !envelope.RootElement.TryGetProperty("body", out var raw) ||
            raw.ValueKind != JsonValueKind.String) return false;
        using var payload = JsonDocument.Parse(raw.GetString()!);
        return payload.RootElement.ValueKind == JsonValueKind.Object && payload.RootElement.TryGetProperty("data", out var rows) &&
            rows.ValueKind == JsonValueKind.Array && rows.GetArrayLength() > 0 && rows.EnumerateArray().All(row =>
                row.ValueKind == JsonValueKind.Object && row.TryGetProperty("champion_id", out var champion) &&
                champion.ValueKind == JsonValueKind.Number && champion.TryGetInt32(out int value) && value == id &&
                row.TryGetProperty("individual_position", out var position) && position.ValueKind == JsonValueKind.String &&
                Queues.Lane(position.GetString()) == Queues.Lane(role));
    }

    static Standing[] MayhemTiers(string html)
    {
        var rows = new List<Standing>();
        string grade = "";
        foreach (Hit m in All(html, "alt=\"([SABCD]) Tier\" width=\"72\"|href=\"/lol/champions/([A-Za-z0-9]+)/aram-mayhem\""))
        {
            if (m.Groups[1].Success) { grade = m.Groups[1].Value; continue; }
            if (grade == "") continue;
            int id = Loadout.Champions.FirstOrDefault(c => c.Value.Id.Equals(m.Groups[2].Value, StringComparison.OrdinalIgnoreCase)).Key;
            if (id != 0) rows.Add(new Standing(id, "", 0, rows.Count + 1, null, null) { Grade = grade, Provider = "Blitz.gg" });
        }
        return rows.Count < 50 ? [] : rows.DistinctBy(r => r.Id).ToArray();
    }

    public static async Task<string[]> ChampionStats(string topic, int id, string lane, CancellationToken token)
    {
        string role = Queues.Lane(lane).ToUpperInvariant();
        if (role == "") return [];
        var section = topic == "One tricks" ? "otp/" + role : topic.ToLowerInvariant() + "?role=" + role;
        var page = await Public($"champions/{Loadout.Champions[id].Id}/{section}", token, topic == "One tricks" ? id : 0, role);
        if (topic != "One tricks")
        {
            var title = Plain(Grab(page, "<title>(.*?)</title>"));
            if (!title.Equals($"{Loadout.Champions[id].Name} {role} {topic} - Blitz.gg", StringComparison.OrdinalIgnoreCase))
                throw new FormatException();
        }
        var results = new List<string>();
        foreach (Hit table in All(page, "<table[ >].*?</table>"))
        {
            var rows = Rows(table.Value).Select(Plain).Where(x => x.Contains('%')).ToArray();
            if (rows.Length == 0) continue;
            if (topic == "Counters") results.Add(results.Count == 0 ? Lang.T("Public.StrongAgainst") : Lang.T("Public.WeakAgainst"));
            else if (topic == "Synergies") results.Add(Lang.T("Public.ChampionHeader"));
            else results.Add(Lang.T("Public.PlayerHeader"));
            results.AddRange(rows);
        }
        return results.ToArray();
    }

    public record ArticlePart(string Text, bool Heading, string[]? Cells = null);
    public record Article(string Title, string Byline, ArticlePart[] Parts);

    public static async Task<Article> ReadArticle(string path, CancellationToken token)
    {
        if (!Regex.IsMatch(path, @"\A(?:new-dawn|aram-mayhem-update|articles/[a-z0-9-]{1,200})\z"))
            throw new FormatException();
        return ParseArticle(await Public(path, token).ConfigureAwait(false), path == "aram-mayhem-update");
    }

    public static Article ParseArticle(string html, bool update)
    {
        var title = Plain(Grab(html, @"<h1\b[^>]*>(.*?)</h1>"));
        var byline = Plain(Grab(html, @"<span class=""byline [^>]*>(.*?)</span>\s*</header>"));
        int start = html.IndexOf(update ? "</h1>" : "<div class=\"article-content ", StringComparison.Ordinal);
        if (title.Length == 0 || start < 0) throw new FormatException();
        var body = Regex.Split(html[start..], @"<(?:section class=""related |div class=""ads-rail-marker |footer\b)",
            RegexOptions.None, TimeSpan.FromSeconds(1))[0];
        var parts = new List<ArticlePart>();
        foreach (Hit m in All(body, @"<(h[2-6]|p|li|tr)\b[^>]*>(.*?)</\1>"))
        {
            var tag = m.Groups[1].Value;
            var content = m.Groups[2].Value;
            var text = Plain(content);
            if (text.Length == 0) continue;
            var cells = tag == "tr" ? All(content, @"<t[dh]\b[^>]*>(.*?)</t[dh]>").Select(c => Plain(c.Groups[1].Value)).ToArray() : null;
            parts.Add(new(tag == "li" ? "• " + text : text, tag[0] == 'h', cells));
        }
        if (parts.Count == 0) throw new FormatException();
        return new(title, byline, parts.ToArray());
    }

    public static string SourceFor(string section) => Sections[section] is "league-classic/items" or "champions/urf" ? "OP.GG" : "Blitz.gg";

    // The role cell only holds an icon, so its alt text is the only source for the Role column.
    public static string RoleLabel(string row) => Grab(row, "alt=\"([^\"]+)\"[^>]*class=\"role-icon\"");

    public static async Task<ListingRow[]> Browse(string section, CancellationToken token)
    {
        var path = Sections[section];
        if (path == "champions/urf")
        {
            var tiers = await Tiers("urf", token);
            return tiers.Select(t => new ListingRow(t.Title, t.Detail)).ToArray();
        }
        if (path == "league-classic/items")
        {
            var page = await Page("classic/items", token);
            return All(page, "<article [^>]*>.*?</article>").Select(m =>
            {
                var name = Plain(Grab(m.Value, "<strong[^>]*>(.*?)</strong>"));
                var detail = Plain(m.Value);
                return new ListingRow(name, detail.StartsWith(name) ? detail[name.Length..].Trim() : detail);
            }).Where(item => item.Name.Length > 0).ToArray();
        }
        if (path == "league-classic/masteries")
        {
            var page = await Fetch("https://blitz.gg/lol/" + path, token).ConfigureAwait(false);
            var raw = Grab(page, @"<script type=""application/json"" [^>]*league-classic/masteries\.json[^>]*>(.*?)</script>");
            using var data = JsonDocument.Parse(raw);
            if (data.RootElement.ValueKind != JsonValueKind.Object || !data.RootElement.TryGetProperty("body", out var body) ||
                body.ValueKind != JsonValueKind.String) throw new FormatException();
            return ClassicPlan.MasteryCatalog(body.GetString()!);
        }
        var html = await Public(path, token);
        var rows = new List<ListingRow>();
        if (path.StartsWith("champions/"))
        {
            string header = "";
            foreach (Hit row in All(html, "<tr[ >].*?</tr>"))
            {
                if (row.Value.Contains("<th")) { header = Plain(row.Value); continue; }
                var cells = All(row.Value, @"<td\b.*?</td>").Select(c => Plain(c.Value)).Where(t => t.Length > 0).ToArray();
                var name = string.Join(" + ", All(row.Value, "alt=\"([^\"]+)\"").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).Where(x => !x.Contains("Tier")));
                if (cells.Length < 2) continue;
                string tier = Grab(row.Value, "alt=\"([SABCD]) Tier\"");
                var role = RoleLabel(row.Value);
                if (path.EndsWith("trios")) cells = [cells[0], name, ..cells.Skip(1)];
                var who = role == "" ? $"{cells[1]}" : $"{role}   {cells[1]}";
                rows.Add(new($"#{cells[0]}   {who}  {tier}", string.Join("     ", cells.Skip(2)))
                {
                    Champions = (path.EndsWith("synergies") ? name : cells[1]).Split(" + ").Select(n => Loadout.Champions.Values.FirstOrDefault(c =>
                        c.Name.Equals(n.Trim(), StringComparison.OrdinalIgnoreCase))).OfType<GuideEntry>().ToArray()
                });
            }
            if (rows.Count > 0) rows.Insert(0, new(section, header));
        }
        else if (path.EndsWith("-augments"))
        {
            string group = "";
            foreach (Hit hit in All(html, "<h3[^>]*>(Prismatic|Gold|Silver) [^<]+</h3>|alt=\"([SABCD]) Tier\".{0,170}?<h4 class=\"name [^>]*>([^<]+)</h4>"))
            {
                if (hit.Groups[1].Success) group = hit.Groups[1].Value;
                else
                {
                    int start = hit.Index + hit.Length;
                    int end = html.IndexOf("</p>", start, StringComparison.Ordinal);
                    var description = end > start && end - start < 2000 ? Plain(html[start..end]) : "";
                    rows.Add(new(WebUtility.HtmlDecode(hit.Groups[3].Value), Lang.T("Public.MasteryRow", MasteryGroup(group), hit.Groups[2].Value, description)));
                }
            }
        }
        else if (path == "league-classic/runes")
        {
            foreach (Hit m in All(html, "/league-classic/runes/imgs/\\d+.webp\" alt=\"([^\"]+)\"[^>]*>\\s*<span[^>]*>([^<]+)</span>"))
                rows.Add(new(WebUtility.HtmlDecode(m.Groups[1].Value), WebUtility.HtmlDecode(m.Groups[2].Value)));
        }
        else
        {
            if (path is "new-dawn" or "aram-mayhem-update") rows.Add(new(Plain(Grab(html, "<title>(.*?)</title>")), Lang.T("Public.ReadInApp"), path));
            foreach (Hit m in All(html, "href=\"/lol/(articles/[a-z0-9-]+)\"[^>]*>.{0,1600}?<h4 class=\"article-title [^>]*>([^<]+)</h4>"))
                rows.Add(new(WebUtility.HtmlDecode(m.Groups[2].Value), Lang.T("Public.ReadInApp"), m.Groups[1].Value));
        }
        return rows.Distinct().ToArray();
    }
}
