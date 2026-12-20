namespace RiftLive;

public abstract record LiveEvent
{
    public sealed record SessionStarted(LeagueClient? Api) : LiveEvent;
    public sealed record RosterLoaded(Roster Roster) : LiveEvent;
    public sealed record MatchEnded(long GameId) : LiveEvent;
    public sealed record RankedResult(long GameId) : LiveEvent;
    public sealed record HistoryReady(Result[] Games) : LiveEvent;
    public sealed record ResultsReleased : LiveEvent;
}

// One match's lifecycle around the League client: who is connected, the loading roster, the party,
// the game that just ended, and the history refresh with its retries. It owns no UI: each call
// returns the events the window renders, so the rules can be driven by a fake client in the checks.
public sealed class LiveSession(CancellationToken stop)
{
    CancellationTokenSource? work;
    LeagueClient? connected;
    Roster? roster;
    long endedGame;
    string[] party = [];

    public LeagueClient? Client => connected;
    public Roster? Roster => roster;
    public History? History { get; private set; }
    public long EndedGame => endedGame;

    public void Close()
    {
        work?.Cancel();
        work?.Dispose();
        work = null;
    }

    // Synchronous part: a new client replaces the previous session immediately, so the window can
    // rebind its panes before the first await.
    public LiveEvent[] Connect(LeagueClient api)
    {
        if (connected == api) return [];
        connected = api;
        roster = null;
        party = [];
        endedGame = 0;
        History = new History(api);
        return [new LiveEvent.SessionStarted(api)];
    }

    public LiveEvent[] Reset()
    {
        Close();
        connected = null;
        History = null;
        roster = null;
        party = [];
        endedGame = 0;
        return [new LiveEvent.SessionStarted(null)];
    }

    public async Task<LiveEvent[]> Apply(string phase, LeagueClient api)
    {
        work?.Cancel();
        work?.Dispose();
        work = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var token = work.Token;
        var events = new List<LiveEvent>(Connect(api));
        if (History is not { } history) return events.ToArray();
        if (phase != "InProgress" && roster?.GameId > 0)
        {
            endedGame = roster.GameId;
            if (roster.QueueId is 420 or 440) events.Add(new LiveEvent.RankedResult(endedGame));
            history.Ranks[endedGame] = roster.Ranks;
            events.Add(new LiveEvent.MatchEnded(endedGame));
        }
        if (phase != "InProgress") roster = null;
        try
        {
            if (phase is "None" or "Lobby" or "EndOfGame" or "Matchmaking") party = [];
            if (phase is "Matchmaking" or "ReadyCheck")
            {
                var group = await Roster.PartyIds(api, token);
                if (!token.IsCancellationRequested) party = group;
                return events.ToArray();
            }
            if (phase == "InProgress")
            {
                endedGame = 0;
                roster = new Roster();
                await roster.Load(api, party, token);
                token.ThrowIfCancellationRequested();
                events.Add(new LiveEvent.RosterLoaded(roster));
            }
            if (phase == "ChampSelect") return events.ToArray();
            // A verified result can arrive before EndOfGame, while the recent list is still stale.
            if (history.Games.Length > 0 && endedGame == 0) return events.ToArray();
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try { await history.Refresh(token, endedGame, roster?.GameId ?? 0); }
                catch (Exception ex) when (endedGame > 0 && Failure.Missing(ex) && !token.IsCancellationRequested)
                {
                    await Task.Delay(3000, token);
                    continue;
                }
                if (token.IsCancellationRequested) return events.ToArray();
                if (endedGame == 0 || history.Games.FirstOrDefault()?.Game.GameId == endedGame)
                {
                    events.Add(new LiveEvent.HistoryReady(history.Games));
                    if (endedGame == 0) return events.ToArray();
                    endedGame = 0;
                    events.Add(new LiveEvent.ResultsReleased());
                    return events.ToArray();
                }
                await Task.Delay(3000, token);
            }
        }
        catch (Exception ex) when (Failure.Missing(ex)) { }
        return events.ToArray();
    }
}
