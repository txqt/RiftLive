using System.IO;
using System.Text.Json;

namespace RiftLive;

public static class LocalProfile
{
    record Account(string? GameName, string? TagLine, string? DisplayName, int SummonerLevel, string? Puuid);
    record Ranked(Queue[]? Queues);
    record Queue(string QueueType, string Tier, string Division, int LeaguePoints, int Wins, int Losses);

    const string path = "lol-summoner/v1/current-summoner";

    static async Task<List<LpNotice>> Notifications(LeagueClient api, CancellationToken token, List<string>? messages = null)
    {
        var notices = new List<LpNotice>();
        try { notices.Add(await api.Read<LpNotice>("lol-ranked/v1/current-lp-change-notification", token)); }
        catch (Exception ex) when (History.Missing(ex) && !token.IsCancellationRequested) { } // 204 outside ranked results.
        try { notices.AddRange(await api.Read<LpNotice[]>("lol-ranked/v1/notifications", token)); }
        catch (Exception ex) when (History.Missing(ex) && !token.IsCancellationRequested)
        { if (notices.Count == 0) messages?.Add(Lang.T("Local.NoLpNotices")); }
        return notices;
    }

    public static async Task RecordLp(LeagueClient api, long gameId, string folder, CancellationToken token)
    {
        var account = (await api.Read<Account>(path, token)).Puuid;
        if (string.IsNullOrWhiteSpace(account)) return;
        // Notifications and match history can arrive in either order.
        var notices = new List<LpNotice>();
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (attempt > 0) await Task.Delay(3000, token);
            notices.AddRange(await Notifications(api, token));
            if (!notices.Any(n => n?.GameId == gameId && n.LeaguePointsDelta.HasValue)) continue;
            FinishedGame? game = null;
            try { game = (await History.Recent(api, token)).FirstOrDefault(g => g.GameId == gameId); }
            catch (Exception ex) when (History.Missing(ex) && !token.IsCancellationRequested)
            { /* The game detail can still be available. */ }
            var result = game == null ? await History.Direct(api, gameId, token) : new Result(game, game.Participants[0]);
            if (result == null) continue;
            if ((await api.Read<Account>(path, token)).Puuid != account) return;
            token.ThrowIfCancellationRequested();
            LpHistory.Merge(folder, account, [result], notices);
            return;
        }
    }

    public static async Task<Profile> Load(LeagueClient api, CancellationToken token, string? lpFolder = null)
    {
        var user = await api.Read<Account>(path, token);
        if (string.IsNullOrEmpty(user.Puuid)) throw new JsonException();
        var id = !string.IsNullOrWhiteSpace(user.GameName) ? user.GameName +
            (string.IsNullOrWhiteSpace(user.TagLine) ? "" : "#" + user.TagLine) : user.DisplayName ?? Lang.T("Local.MyAccount");
        var messages = new List<string>();
        Ranked? ranked = null;
        try { ranked = await api.Read<Ranked>("lol-ranked/v1/current-ranked-stats", token); }
        catch (Exception ex) when (History.Missing(ex) && !token.IsCancellationRequested) { messages.Add(Lang.T("Local.RankUnavailable")); }
        Rank? Find(string type)
        {
            var q = ranked?.Queues?.FirstOrDefault(x => x?.QueueType == type);
            return q == null || string.IsNullOrWhiteSpace(q.Tier) || q.Tier is "NONE" or "UNRANKED" ? null :
                new(type, q.Tier, q.Division, q.LeaguePoints, q.Wins, q.Losses);
        }
        var notices = lpFolder == null ? [] : await Notifications(api, token, messages);
        var history = new History(api);
        try { await history.Refresh(token); }
        catch (Exception ex) when (History.Missing(ex) && !token.IsCancellationRequested) { messages.Add(Lang.T("Local.HistoryUnavailable")); }
        if ((await api.Read<Account>(path, token)).Puuid != user.Puuid) throw new JsonException();
        token.ThrowIfCancellationRequested();
        LpHistory? lp = null;
        if (lpFolder != null)
        {
            try { lp = LpHistory.Merge(lpFolder, user.Puuid, history.Games, notices); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            { messages.Add(Lang.T("Local.LpFileUnavailable")); }
        }
        var games = new List<RecentGame>();
        foreach (var r in history.Games)
        {
            var g = r.Game;
            if (r.Me.Stats.Win == null || g.GameCreation is <= 0 or > 253402300799999) continue;
            var labels = Ratings.Labels(g);
            var players = g.Participants.OrderBy(g.Squad).Select(p => new Participant("", p.Champion?.Name ?? Lang.T("Draft.ChampionId", p.ChampionId),
                p.Stats.Win == true, p.Stats.Kills, p.Stats.Deaths, p.Stats.Assists, p.Stats.TotalMinionsKilled,
                p.Stats.NeutralMinionsKilled, p.Stats.GoldEarned, g.Arena ? 0 : p.TeamId, null, null, p.Stats.TotalDamageDealtToChampions)
            {
                PlayerSubteamId = p.Stats.PlayerSubteamId, SubteamPlacement = p.Stats.SubteamPlacement,
                LocalLabel = p.Badge != "" ? Lang.T("Local.BadgePrefix") + p.Badge : p.ParticipantId == r.Me.ParticipantId ? Lang.T("Local.You") : Lang.T("Live.Player"),
                Rank = labels.GetValueOrDefault(p.ParticipantId, "")
            }).ToArray();
            games.Add(new(r.Me.Champion?.Name ?? Lang.T("Draft.ChampionId", r.Me.ChampionId), r.Me.Stats.Win.Value, g.QueueId,
                DateTimeOffset.FromUnixTimeMilliseconds(g.GameCreation), g.GameDuration, r.Me.Stats.Score, r.Me.Stats.GoldEarned, players)
                { Source = r, Rank = labels.GetValueOrDefault(r.Me.ParticipantId, "") });
        }
        return new(id, "League Client", user.SummonerLevel, Find("RANKED_SOLO_5x5"), Find("RANKED_FLEX_SR"),
            games, messages.Count == 0 ? null : string.Join(" ", messages)) { Lp = lp };
    }
}
