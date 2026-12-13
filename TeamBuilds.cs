using System.Globalization;
using System.Net;
using Hit = System.Text.RegularExpressions.Match;

namespace RiftLive;

public static partial class Meta
{
    public record Pair(int Champion, string Lane, string Rate, string Games);
    public record TeamBuild(Recommendation Build, int[] Allies);
    public record TeamSamples(Pair[] Pairs, TeamBuild[] Builds, int Checked)
    {
        public Recommendation[] For(int[] allies)
        {
            var rows = new List<Recommendation>();
            foreach (var sample in Builds)
            {
                var shared = sample.Allies.Intersect(allies).Where(Loadout.Champions.ContainsKey).ToArray();
                if (shared.Length == 0) continue;
                var names = string.Join(", ", shared.Select(id => Loadout.Champions[id].Name));
                rows.Add(sample.Build with { Stats = sample.Build.Stats + " · Played with " + names });
            }
            foreach (var pair in Pairs.Where(p => allies.Contains(p.Champion) && Loadout.Champions.ContainsKey(p.Champion)))
                rows.Add(new("Master+ · " + Loadout.Champions[pair.Champion].Name, [], [], "",
                    $"{pair.Lane} · {pair.Rate} wins · {pair.Games} games · Pair stats only", null));
            return rows.ToArray();
        }
    }

    public static async Task<TeamSamples> TeamGuides(Advice guide, CancellationToken token)
    {
        if (guide.Mode != "ranked" || guide.Queue is not (0 or 420) || Lane(guide.Lane) == "" || guide.Patch == "") throw new FormatException();
        var pairs = new List<Pair>();
        var matches = new List<TeamBuild>();
        int checkedGames = 0;
        try
        {
            var table = await Page($"champions/{Key(guide.Id)}/synergies/{Lane(guide.Lane)}?tier=master_plus", token);
            if (SelectedLane(table, guide.Lane) && table.Contains("value=\"master_plus\" selected=\"\"") && Grab(table, @"<title>[^<]+?Patch ([0-9.]+)") == guide.Patch)
            {
                foreach (var row in Rows(table))
                {
                    var champ = ChampionNumber(Grab(row, @"/lol/champions/(\w+)/build/"));
                    var lane = Lane(Grab(row, @"/build/(\w+)"));
                    var stats = All(Plain(row), @"[\d.]+% ([\d,]+) ([\d.]+%)$").FirstOrDefault();
                    if (champ != 0 && lane != "" && stats != null) pairs.Add(new(champ, lane, stats.Groups[2].Value, stats.Groups[1].Value));
                }
            }
        }
        catch (Exception ex) when (AdviceView.Unavailable(ex) && !token.IsCancellationRequested) { }
        var html = await Page("probuilds/champions/" + Key(guide.Id), token, true);
        var pros = ParsePros(html, guide.Id);
        // Bound public detail requests to three recent, same-patch matches per explicit selection.
        foreach (Hit link in All(html, @"href=""(/probuilds/matches/([a-z0-9]+)/([\w%-]+)/([0-9]{13})/(10|[1-9]))"""))
        {
            token.ThrowIfCancellationRequested();
            var region = link.Groups[2].Value;
            var played = link.Groups[4].Value;
            int participant = Number(link.Groups[5].Value);
            var pro = pros.FirstOrDefault(p => p.Patch == guide.Patch && p.Position == guide.Lane &&
                p.Region == region.ToUpperInvariant() && p.Played?.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) == played &&
                p.Participant == participant && p.MatchKey == Uri.UnescapeDataString(link.Groups[3].Value));
            if (pro == null) continue;
            if (checkedGames == 3) break;
            checkedGames++;
            try
            {
                var detail = await Web.GetStringAsync("https://esports.op.gg" + link.Groups[1].Value, token);
                var url = WebUtility.HtmlDecode(Grab(detail, @"href=""(https://op\.gg/lol/summoners/[a-z0-9]+/[\w%.-]+/matches/[\w%-]+/\d{13})"""));
                if (!url.StartsWith("https://op.gg/lol/summoners/" + region + "/", StringComparison.Ordinal) ||
                    !url.EndsWith("/matches/" + link.Groups[3].Value + "/" + played, StringComparison.Ordinal)) continue;
                var match = await Web.GetStringAsync(url, token);
                var team = ReadTeam(match.Replace("\\\"", "\""), guide, pro);
                if (team != null) matches.Add(team);
            }
            catch (Exception ex) when (AdviceView.Unavailable(ex) && !token.IsCancellationRequested) { }
        }
        return new(pairs.ToArray(), matches.ToArray(), checkedGames);
    }

    public static TeamBuild? ReadTeam(string page, Advice guide, Recommendation pro)
    {
        if (pro.MatchKey == "" || !page.Contains($"\"id\":\"{pro.MatchKey}\",\"created_at\":") ||
            !page.Contains($"\"game_version\":\"{guide.Patch}\"") || !page.Contains("\"game_type\":\"SOLORANKED\"")) return null;
        var players = All(page, @"""participant_id"":(\d+),""champion_id"":(\d+),""team_key"":""(RED|BLUE)"",""role"":""[A-Z_]+"",""items"":\[([0-9,null]*)\]")
            .Select(m => new { Slot = Number(m.Groups[1].Value), Champion = Number(m.Groups[2].Value), Side = m.Groups[3].Value,
                Items = m.Groups[4].Value.Split(',').Where(s => Number(s) > 0) }).ToArray();
        if (players.Length != 10 || players.Any(p => p.Slot is < 1 or > 10 || p.Champion == 0) ||
            players.DistinctBy(p => p.Slot).Count() != 10 || players.DistinctBy(p => p.Champion).Count() != 10) return null;
        var me = players.FirstOrDefault(p => p.Slot == pro.Participant && p.Champion == guide.Id && p.Items.SequenceEqual(pro.Items));
        if (me == null) return null;
        var allies = players.Where(p => p.Side == me.Side && p.Slot != me.Slot).Select(p => p.Champion).ToArray();
        return allies.Length == 4 ? new(pro, allies) : null;
    }
}
