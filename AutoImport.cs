using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace RiftLive;

public record ImportOptions(bool Items, bool Runes, bool Spells, int Flash = 0, int Strategy = 0)
{
    public int[] Arrange(int[] spells) => spells.Length == 2 && spells.Contains(4) && Flash is 1 or 2 && spells[Flash - 1] != 4
        ? [spells[1], spells[0]] : spells;

    public bool Any => Items || Runes || Spells;
}

public class AutoImport
{
    readonly HashSet<(long, int)> attempted = [];

    public static PlayerBuild[] Sets(Advice data, int strategy, IEnumerable<Recommendation> pros)
    {
        var normal = data.Build;
        var candidates = new List<PlayerBuild>();
        if (strategy is 2 or 3)
        {
            foreach (var row in pros.Where(p => p.Patch == data.Patch && data.Lane != "" && data.Lane == p.Position))
            {
                var build = Loadout.Suggested(data.Id, row.Items, []);
                if (build.Items.Length >= 2)
                    candidates.Add(build with { Name = Lang.T("Import.ProName", row.Kind, Loadout.Champions.GetValueOrDefault(row.Opponent)?.Name ?? "—") });
                if (candidates.Count == 2) break;
            }
        }
        if (strategy == 1)
        {
            var best = data with { Rows = data.Rows.OrderByDescending(r => r.Win).ToArray() };
            candidates.Add(best.Build with { Name = Lang.T("Import.WinRateName", normal.Name) });
        }
        candidates.Add(normal);
        return candidates.Where(b => b.Items.Length > 0).DistinctBy(b => string.Join(",", b.Items)).ToArray();
    }

    public async Task<string> Apply(LeagueClient api, DraftSession shown, Advice data, ImportOptions options,
        string? folder, CancellationToken token, Recommendation[]? pros = null)
    {
        if (Queues.BotRift(shown.QueueId) || !options.Any || !shown.Active || !shown.Locked || shown.Me?.ChampionId != data.Id ||
            shown.Source != data.Mode || (data.Queue != 0 && data.Queue != shown.QueueId) || !data.AutoEligible || !attempted.Add((shown.GameId, data.Id))) return "";
        var report = new List<string>();
        var build = data.Build;
        bool storageFailed = false;
        async Task Try(string name, Func<Task> send)
        {
            if (token.IsCancellationRequested) return;
            try { await send(); report.Add(Lang.T("Import.Applied", name)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                storageFailed = true;
                report.Add(LeagueClient.CorruptStorage(ex) ? LeagueClient.StorageWarning :
                    Lang.T("Import.NotConfirmedStorage", name));
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or JsonException or OperationCanceledException)
            { report.Add(Lang.T("Import.NotConfirmed", name)); }
        }
        if (options.Items) await Try(Lang.T("Import.ItemFile"), async () =>
        {
            var now = await api.Refresh(shown, token);
            token.ThrowIfCancellationRequested();
            var eligible = (pros ?? []).Where(p => options.Strategy != 3 ||
                p.Opponent > 0 && now.TheirTeam.Any(enemy => enemy.ChampionId == p.Opponent));
            var sets = Sets(data, options.Strategy, eligible);
            if (options.Strategy >= 2 && sets.FirstOrDefault()?.Name.StartsWith("Pro ") != true)
                report.Add(Lang.T("Import.NoMatchingPro"));
            Loadout.Install(folder ?? throw new IOException(), now, sets);
        });
        if (!storageFailed && options.Runes)
        {
            if (data.Perks.Length != 9) report.Add(Lang.T("Import.NoRuneRecommendation"));
            else await Try(Lang.T("Import.Runes"), () => api.CreatePage(shown, build, data.Perks[6..], token));
        }
        if (!storageFailed && options.Spells)
        {
            var pair = options.Arrange(data.Spells);
            if (pair.Length != 2 || !pair.All(Loadout.Spells.ContainsKey)) report.Add(Lang.T("Import.NoSpellRecommendation"));
            else if (shown.Me.Spell1Id == pair[0] && shown.Me.Spell2Id == pair[1]) report.Add(Lang.T("Import.SpellsUnchanged"));
            else await Try(Lang.T("Import.Spells"), () => api.SetSpells(shown, pair[0], pair[1], token));
        }
        return string.Join("  ·  ", report);
    }
}
