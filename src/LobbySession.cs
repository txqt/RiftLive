namespace RiftLive;

// The lobby session around LeagueClient: which lobby is current, which queue list is fresh, which
// poll answer is stale, and the resolved summoner names. No WPF, so the stale-response rules can be
// checked without a window.
public sealed class LobbySession
{
    public record State(string Phase, Lobby? Lobby, PlayQueue[] Queues, bool Ready, string? Error, bool Busy);

    readonly Dictionary<long, string> names = [];
    int revision;
    bool loading, busy, ready;
    DateTime refreshAt;
    LeagueClient? client;
    string phase = "";
    Lobby? lobby;
    PlayQueue[] queues = [];
    string? error;

    public LeagueClient? Client => client;
    public State Current { get; private set; } = new("", null, [], false, null, false);

    public static string PollError => Lang.T("Play.PollError");

    void Publish() => Current = new(phase, lobby, queues, ready, error, busy);

    public void Reset()
    {
        revision++;
        loading = busy = ready = false;
        refreshAt = default;
        client = null;
        phase = "";
        lobby = null;
        queues = [];
        error = null;
        names.Clear();
        Publish();
    }

    public async Task Poll(LeagueClient api, string current, CancellationToken token)
    {
        if (api != client || current != phase)
        {
            revision++;
            if (api != client) refreshAt = default;
            client = api;
            phase = current;
            ready = false;
            lobby = null;
            error = null;
            Publish();
        }
        if (loading || busy || current is not ("None" or "Lobby" or "Matchmaking")) return;
        if (current == "None" && ready && DateTime.UtcNow < refreshAt) return;
        var version = revision;
        loading = true;
        try
        {
            if (DateTime.UtcNow >= refreshAt)
            {
                var modes = await api.Queues(token);
                if (revision != version) return;
                queues = modes;
                refreshAt = DateTime.UtcNow.AddSeconds(modes.Length == 0 ? 5 : 60);
            }
            var party = current == "None" ? null : await api.CurrentLobby(token);
            if (revision != version) return;
            if (party != null) party = await Named(api, party, token);
            if (revision != version) return;
            lobby = party;
            error = null;
            ready = true;
        }
        catch (Exception ex) when (Failure.Expected(ex))
        {
            if (revision != version) return;
            ready = false;
            lobby = null;
            error = PollError;
        }
        finally
        {
            loading = false;
            Publish();
        }
    }

    async Task<Lobby> Named(LeagueClient api, Lobby shown, CancellationToken token)
    {
        foreach (var id in shown.Members.Where(m => string.IsNullOrWhiteSpace(m.SummonerName)).Select(m => m.SummonerId).Distinct())
        {
            if (names.ContainsKey(id)) continue;
            try { names[id] = await api.RiotId(id, token) ?? ""; }
            catch (Exception ex) when (Failure.Expected(ex)) { names[id] = ""; }
        }
        return shown.WithNames(names);
    }

    public Task<string?> Run(Func<LeagueClient, Lobby, Task> action) =>
        Current.Lobby is { } shown && client is { } api ? Guarded(() => action(api, shown)) : Task.FromResult<string?>(null);

    public Task<string?> Run(Func<LeagueClient, Task> action) =>
        client is { } api ? Guarded(() => action(api)) : Task.FromResult<string?>(null);

    // One revision guard for every action: its answer is applied only if nothing else ran meanwhile.
    async Task<string?> Guarded(Func<Task> action)
    {
        if (busy) return null;
        var version = ++revision;
        busy = true;
        error = null;
        Publish();
        string? message = null;
        try { await action(); }
        catch (InvalidOperationException ex) when (Failure.Kind(ex) == FailureKind.Rejected) { message = ex.Message; }
        catch (Exception ex) when (Failure.Expected(ex)) { message = Lang.T("Play.ActionNotConfirmed"); }
        finally
        {
            if (version == revision)
            {
                // The action changed the lobby: show nothing until the next poll reads it again.
                lobby = null;
                ready = false;
            }
            busy = false;
            Publish();
        }
        return message;
    }
}
