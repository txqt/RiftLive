using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace RiftLive;

public partial class PlayPane : UserControl
{
    // Offline fallback list; a property so the labels follow the language setting.
    static PlayQueue[] Examples =>
    [
        new(400, Lang.T("Mode.NormalDraft"), "kSummonersRift"), new(420, Lang.T("Mode.SoloDuo"), "kSummonersRift"),
        new(440, Lang.T("Mode.Flex"), "kSummonersRift"), new(480, Lang.T("Mode.Swiftplay"), "kSummonersRift"),
        new(450, Lang.T("Mode.Aram"), "kARAM"), new(2400, Lang.T("Mode.AramMayhem"), "kARAM"), new(1750, Lang.T("Mode.Arena"), null)
    ];
    static readonly string[] GroupOrder = ["Summoner’s Rift", "ARAM", "LoL Classic", "Arena", "Co-op vs AI", "TFT", "Other"];
    record Group(string Name, PlayQueue[] Modes)
    {
        public string Label => Name switch
        {
            "Summoner’s Rift" => Lang.T("LobbyGroup.Rift"), "ARAM" => Lang.T("LobbyGroup.Aram"),
            "LoL Classic" => Lang.T("LobbyGroup.Classic"), "Arena" => Lang.T("LobbyGroup.Arena"),
            "Co-op vs AI" => Lang.T("LobbyGroup.CoOp"), "TFT" => Lang.T("LobbyGroup.Tft"), _ => Lang.T("LobbyGroup.Other")
        };
        public string CountLabel => Modes.Length == 1 ? Lang.T("Play.OneMode") : Lang.T("Play.ModeCount", Modes.Length);
        public string? Map => Name switch
        {
            "Summoner’s Rift" => "/RiftLive;component/Portraits/map11.png",
            "ARAM" => "/RiftLive;component/Portraits/map12.png",
            "LoL Classic" => "/RiftLive;component/Portraits/map453.png",
            "Arena" => "/RiftLive;component/Portraits/map30.png",
            _ => null
        };
        public string? Symbol => Name switch
        {
            "Co-op vs AI" => "M2,6 H22 V22 H2 Z M12,6 V1 M8,11 V15 M16,11 V15 M9,18 H15",
            "TFT" => "M2,2 H22 V22 H2 Z M2,12 H22 M12,2 V22 M4,4 L10,10 M14,14 L20,20",
            "Other" => "M12,1 L23,12 L12,23 L1,12 Z M7,12 H17 M12,7 V17",
            _ => null
        };
    }

    LeagueClient? client;
    CancellationToken stop;
    string phase = "";
    Lobby? lobby;
    PlayQueue[] queues = [];
    DateTime refreshAt;
    bool ready, loading, busy;
    int revision;
    // Rebuilt only when the party changes, so the buttons do not flicker on every poll.
    string membersKey = "";
    // The lobby JSON carries no player names, so each id is resolved once per session.
    readonly Dictionary<long, string> names = [];

    record MemberRow(long SummonerId, string Name, Visibility Manage);

    public PlayPane()
    {
        InitializeComponent();
        // Re-runs the labels when the language changes; it reads only fields.
        Lang.Changed += () => { FillPositions(); if (queues.Length > 0) ShowModes(queues, true); else GroupName.Text = Lang.T("Play.NoModes"); Update(); };
        FillPositions();
        Groups.SelectionChanged += (_, _) =>
        {
            var group = Groups.SelectedItem as Group;
            GroupName.Text = group?.Label ?? Lang.T("Play.NoModes");
            Modes.ItemsSource = group?.Modes;
            Modes.SelectedIndex = group == null ? -1 : 0;
        };
        Modes.SelectionChanged += (_, _) => Update();
        First.SelectionChanged += (_, _) => Update();
        Second.SelectionChanged += (_, _) => Update();
        DataObject.AddPastingHandler(InviteName, PasteInvite);
        DataObject.AddPastingHandler(InviteTag, PasteInvite);
        Reset();
    }

    // A copied Riot ID ("Name#TAG") fills both boxes instead of landing whole in one.
    void PasteInvite(object sender, DataObjectPastingEventArgs e)
    {
        if (e.DataObject.GetData(DataFormats.UnicodeText) is not string text || !Lobby.SplitRiotId(text, out var name, out var tag)) return;
        InviteName.Text = name;
        InviteTag.Text = tag;
        e.CancelCommand();
    }

    void ShowModes(PlayQueue[] modes, bool force = false)
    {
        if (!force && queues.SequenceEqual(modes)) return;
        var selected = (Modes.SelectedItem as PlayQueue)?.Id;
        queues = modes;
        var groups = queues.GroupBy(q => q.Group).OrderBy(g => Array.IndexOf(GroupOrder, g.Key))
            .Select(g => new Group(g.Key, g.ToArray())).ToArray();
        Groups.ItemsSource = groups;
        Groups.SelectedItem = groups.FirstOrDefault(g => g.Modes.Any(q => q.Id == selected)) ?? groups.FirstOrDefault();
        if (queues.FirstOrDefault(q => q.Id == selected) is { } previous) Modes.SelectedItem = previous;
    }

    public void Reset()
    {
        revision++;
        client = null;
        phase = "";
        ready = false;
        lobby = null;
        membersKey = "";
        names.Clear();
        Feedback.Text = "";
        ShowModes(Examples);
        Update();
    }

    public async Task Poll(LeagueClient? api, string current, CancellationToken token)
    {
        if (api == null) { if (client != null) Reset(); return; }
        if (api != client || current != phase)
        {
            revision++;
            if (api != client) refreshAt = default;
            client = api;
            phase = current;
            stop = token;
            ready = false;
            lobby = null;
            Feedback.Text = "";
            Update();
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
                ShowModes(modes);
                refreshAt = DateTime.UtcNow.AddSeconds(modes.Length == 0 ? 5 : 60);
            }
            var party = current == "None" ? null : await api.CurrentLobby(token);
            if (revision != version) return;
            if (party != null) party = await Named(api, party, token);
            if (revision != version) return;
            if (party?.LocalMember != lobby?.LocalMember || party?.PartyId != lobby?.PartyId || party?.GameConfig != lobby?.GameConfig)
            {
                First.SelectedValue = party?.LocalMember.FirstPositionPreference;
                Second.SelectedValue = party?.LocalMember.SecondPositionPreference;
            }
            lobby = party;
            if (Feedback.Text == PollError) Feedback.Text = "";
            ready = true;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException)
        {
            if (revision != version) return;
            ready = false;
            lobby = null;
            Feedback.Text = PollError;
        }
        finally { loading = false; Update(); }
    }

    static string PollError => Lang.T("Play.PollError");

    async Task<Lobby> Named(LeagueClient api, Lobby shown, CancellationToken token)
    {
        foreach (var id in shown.Members.Where(m => string.IsNullOrWhiteSpace(m.SummonerName)).Select(m => m.SummonerId).Distinct())
        {
            if (names.ContainsKey(id)) continue;
            try { names[id] = await api.RiotId(id, token) ?? ""; }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException) { names[id] = ""; }
        }
        return shown.WithNames(names);
    }

    // Rebuilt on language change; the chosen positions are kept by role id.
    void FillPositions()
    {
        var first = First.SelectedValue;
        var second = Second.SelectedValue;
        First.ItemsSource = Second.ItemsSource = new Dictionary<string, string>
        {
            ["TOP"] = Lang.T("Play.Top"), ["JUNGLE"] = Lang.T("Play.Jungle"), ["MIDDLE"] = Lang.T("Play.Mid"),
            ["BOTTOM"] = Lang.T("Play.Bot"), ["UTILITY"] = Lang.T("Play.Support")
        };
        if (first != null) First.SelectedValue = first;
        if (second != null) Second.SelectedValue = second;
    }

    void Update()
    {
        bool enabled = ready && !busy && !stop.IsCancellationRequested;
        bool inLobby = enabled && phase == "Lobby" && lobby != null;
        bool searching = phase == "Matchmaking";
        var first = First.SelectedValue as string;
        var second = Second.SelectedValue as string;
        bool changed = lobby?.Positions == true && (first != lobby.LocalMember.FirstPositionPreference || second != lobby.LocalMember.SecondPositionPreference);
        Connection.Text = client == null ? Lang.T("Play.Offline") : Lang.T("Play.Connected");
        State.Text = phase switch
        {
            "Matchmaking" => Lang.T("Play.PhaseSearching"), "ReadyCheck" => Lang.T("Play.PhaseFound"), "ChampSelect" => Lang.T("Play.PhaseChampSelect"),
            "InProgress" => Lang.T("Play.PhaseInGame"), "Lobby" => Lang.T("Play.PhaseInLobby"), "None" or "" => Lang.T("Play.PhaseNoLobby"), _ => phase
        };
        LobbyName.Text = lobby == null ? Lang.T("Play.CurrentLobby") : queues.FirstOrDefault(q => q.Id == lobby.GameConfig.QueueId)?.Label ?? Lang.T("Play.Queue", lobby.GameConfig.QueueId);
        Create.IsEnabled = enabled && phase == "None" && Modes.SelectedItem is PlayQueue { Available: true };
        Leave.IsEnabled = inLobby;
        Roles.Visibility = lobby?.Positions == true && !searching ? Visibility.Visible : Visibility.Collapsed;
        Roles.IsEnabled = inLobby;
        Apply.IsEnabled = inLobby && changed && Lobby.ValidPositions(first, second);
        Find.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
        Find.IsEnabled = inLobby && lobby!.CanSearch && !changed;
        Cancel.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        Cancel.IsEnabled = enabled && searching && lobby?.LocalMember.IsLeader == true;
        // The post-game screens have no lobby to read, so this button does not wait for `ready`.
        bool ending = phase is "WaitingForStats" or "PreEndOfGame" or "EndOfGame";
        SkipEnd.Visibility = ending ? Visibility.Visible : Visibility.Collapsed;
        SkipEnd.IsEnabled = ending && client != null && !busy && !stop.IsCancellationRequested;
        MemberSection.Visibility = inLobby ? Visibility.Visible : Visibility.Collapsed;
        Invite.IsEnabled = InviteName.IsEnabled = InviteTag.IsEnabled = inLobby && lobby?.IsLeader == true;
        var key = lobby == null ? "" : $"{lobby.PartyId}|{lobby.IsLeader}|{string.Join(",", lobby.Members.Select(m => $"{m.SummonerId}:{m.Name}:{m.IsLeader}"))}";
        if (key != membersKey)
        {
            membersKey = key;
            MemberList.ItemsSource = lobby?.Members.Select(member => new MemberRow(member.SummonerId,
                (member.IsLeader ? "★  " : "") + member.Name,
                lobby.IsLeader && member.SummonerId != lobby.LocalMember.SummonerId ? Visibility.Visible : Visibility.Collapsed)).ToArray();
        }
        Hint.Text = phase switch
        {
            _ when client == null => Lang.T("Play.HintOpenClient"),
            _ when busy => Lang.T("Play.HintBusy"),
            not ("None" or "Lobby" or "Matchmaking") => Lang.T("Play.HintUnavailable"),
            _ when !ready => Lang.T("Play.HintUpdating"),
            "None" => Lang.T("Play.HintChooseMode"),
            "Matchmaking" => Lang.T("Play.HintSearching"),
            _ when changed => Lang.T("Play.HintPositions"),
            _ when lobby?.LocalMember.IsLeader == false => Lang.T("Play.HintLeader"),
            _ when lobby?.CanSearch == true => Lang.T("Play.HintReady"),
            _ when lobby?.GameConfig.ShowQuickPlaySlotSelection == true => Lang.T("Play.HintQuickPlay"),
            _ => Lang.T("Play.HintCheck")
        };
    }

    async void Act(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { IsEnabled: true } || client is not { } api || !ready || busy || stop.IsCancellationRequested) return;
        var version = ++revision;
        busy = true;
        Feedback.Text = "";
        Update();
        try
        {
            if (sender == Create && Modes.SelectedItem is PlayQueue mode) await api.CreateLobby(mode.Id, stop);
            else if (lobby is { } shown)
            {
                if (sender == Leave) await api.LeaveLobby(shown, stop);
                else if (sender == Find) await api.FindMatch(shown, stop);
                else if (sender == Cancel) await api.CancelSearch(shown, stop);
                else if (sender == Invite)
                {
                    var tag = InviteTag.Text.Trim();
                    await api.Invite(shown, tag.Length == 0 ? InviteName.Text : $"{InviteName.Text.Trim()}#{tag}", stop);
                    InviteName.Text = InviteTag.Text = "";
                }
                else if (sender == Apply && First.SelectedValue is string first && Second.SelectedValue is string second)
                    await api.SetPositions(shown, first, second, stop);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException)
        {
            if (version == revision)
            {
                Feedback.Text = ex is InvalidOperationException and not ObjectDisposedException ? ex.Message : Lang.T("Play.ActionNotConfirmed");
                refreshAt = default;
            }
        }
        finally { busy = ready = false; Update(); }
    }

    async void SkipEndGame(object sender, RoutedEventArgs e)
    {
        if (client is not { } api || busy || stop.IsCancellationRequested) return;
        var version = ++revision;
        busy = true;
        Feedback.Text = "";
        Update();
        try { await api.SkipEndGame(phase, stop); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException)
        {
            if (version == revision)
                Feedback.Text = ex is InvalidOperationException and not ObjectDisposedException ? ex.Message : Lang.T("Play.ActionNotConfirmed");
        }
        finally { busy = false; Update(); }
    }

    async void KickMember(object sender, RoutedEventArgs e) => await Manage(sender, (api, shown, member) => api.Kick(shown, member.SummonerId, stop));

    async void MakeLeader(object sender, RoutedEventArgs e) => await Manage(sender, (api, shown, member) => api.Promote(shown, member.SummonerId, stop));

    async Task Manage(object sender, Func<LeagueClient, Lobby, MemberRow, Task> action)
    {
        if (busy || sender is not FrameworkElement { Tag: MemberRow member } || lobby is not { } shown ||
            client is not { } api || stop.IsCancellationRequested) return;
        var version = ++revision;
        busy = true;
        Feedback.Text = "";
        Update();
        try { await action(api, shown, member); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException)
        {
            if (version == revision)
                Feedback.Text = ex is InvalidOperationException and not ObjectDisposedException ? ex.Message : Lang.T("Play.ActionNotConfirmed");
        }
        finally
        {
            if (version == revision) { lobby = null; membersKey = ""; }
            busy = false;
            Update();
        }
    }
}
