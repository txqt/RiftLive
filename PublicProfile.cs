using System.Net;
using System.Text.RegularExpressions;

namespace RiftLive;

public static partial class Meta
{
    public record PublicProfile(string Name, string Level, string Solo, string Flex, string[] Champions);

    public static async Task<PublicProfile> LookupPublic(string id, string platform, CancellationToken token)
    {
        var parts = RiotApi.PlayerId(id);
        var server = OpggServer(platform);
        var slug = string.Join("-", parts.Select(Uri.EscapeDataString));
        var html = await Web.GetStringAsync($"https://op.gg/lol/summoners/{server}/{slug}", token).ConfigureAwait(false);
        return ParsePublicProfile(html, id, platform);
    }

    public static PublicProfile ParsePublicProfile(string html, string id, string platform)
    {
        var parts = RiotApi.PlayerId(id);
        var server = OpggServer(platform);
        var page = Regex.Replace(html, @"<script\b.*?</script>|<style\b.*?</style>|<!--.*?-->", "", RegexOptions.Singleline, TimeSpan.FromSeconds(2));
        var canonical = Grab(page, @"rel=""canonical"" href=""https://op\.gg/lol/summoners/([a-z0-9]+)/");
        var heading = Grab(page, @"<h1\b[^>]*>(.*?)</h1>");
        var identity = All(heading, @"<span\b[^>]*>([^<]+)</span>").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value).Trim()).ToArray();
        if (canonical != server || identity.Length != 2 || !identity[0].Equals(parts[0], StringComparison.OrdinalIgnoreCase) ||
            !identity[1].Equals("#" + parts[1], StringComparison.OrdinalIgnoreCase)) throw new FormatException();

        var level = Grab(page, @"<span[^>]*>\s*(\d{1,6})\s*</span></div></div></div>(?:(?!<span).){0,480}<h1\b");
        string Rank(string label)
        {
            var section = Plain(Grab(page, $"<span>{label}</span>(.*?)</section>"));
            if (section.StartsWith("Unranked", StringComparison.Ordinal)) return "Unranked";
            var current = Grab(section, @"^((?:Iron|Bronze|Silver|Gold|Platinum|Emerald|Diamond|Master|Grandmaster|Challenger)(?: [1-4IV]+)? [\d,]+ LP(?: [\d,]+W [\d,]+L(?: Win rate \d+%)?)?)");
            return current == "" ? "Not available" : current;
        }
        var champions = new List<string>();
        var start = page.IndexOf("most-played champions", StringComparison.OrdinalIgnoreCase);
        if (start >= 0)
        {
            var section = page.Substring(start, Math.Min(page.Length - start, 48000));
            foreach (System.Text.RegularExpressions.Match m in All(section, @"<a\b[^>]*>([^<>]{1,40})</a><span[^>]*>CS (.{1,1600}?) games<"))
            {
                var name = Plain(m.Groups[1].Value);
                var stats = Plain(m.Groups[2].Value);
                if (ChampionNumber(name) == 0 || !Regex.IsMatch(stats, @"^[\d., ()]+[\d.]+:1 KDA [\d.]+ / [\d.]+ / [\d.]+ \d+% [\d,]+$")) continue;
                champions.Add($"{name}   ·   CS {stats} games");
                if (champions.Count == 7) break;
            }
        }
        return new(string.Concat(identity) + "   ·   " + platform, level == "" ? "Level unavailable" : "Level " + level,
            Rank("Ranked Solo/Duo"), Rank("Ranked Flex"), champions.ToArray());
    }
}
