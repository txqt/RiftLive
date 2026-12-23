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

    readonly LobbySession session = new();
    CancellationToken stop;
    // The queue list the UI currently shows, so a poll that returns the same list does not rebuild it.
    PlayQueue[] shownQueues = [];
    // Rebuilt only when the party changes, so the buttons do not flicker on every poll.
    string membersKey = "";

    record MemberRow(long SummonerId, string Name, Visibility Leader, Visibility Manage);

    public PlayPane()
    {
        InitializeComponent();
        // Re-runs the labels when the language changes; it reads only fields.
        Lang.Changed += () =>
        {
            FillPositions();
            ShowModes(session.Client == null ? Examples : session.Current.Queues, true);
            Update();
        };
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
        if (!force && shownQueues.SequenceEqual(modes)) return;
        shownQueues = modes;
        var selected = (Modes.SelectedItem as PlayQueue)?.Id;
        var groups = modes.GroupBy(q => q.Group).OrderBy(g => Array.IndexOf(GroupOrder, g.Key))
            .Select(g => new Group(g.Key, g.ToArray())).ToArray();
        Groups.ItemsSource = groups;
        Groups.SelectedItem = groups.FirstOrDefault(g => g.Modes.Any(q => q.Id == selected)) ?? groups.FirstOrDefault();
        if (modes.FirstOrDefault(q => q.Id == selected) is { } previous) Modes.SelectedItem = previous;
    }

    public void Reset()
    {
        session.Reset();
        membersKey = "";
        Feedback.Text = "";
        ShowModes(Examples, true);
        Update();
    }

    public async Task Poll(LeagueClient? api, string current, CancellationToken token)
    {
        stop = token;
        if (api == null) { if (session.Client != null) Reset(); return; }
        bool fresh = session.Client != api || session.Current.Phase != current;
        var before = session.Current.Lobby;
        await session.Poll(api, current, token);
        var after = session.Current;
        if (after.Queues.Length > 0) ShowModes(after.Queues);
        if (after.Lobby?.LocalMember != before?.LocalMember || after.Lobby?.PartyId != before?.PartyId || after.Lobby?.GameConfig != before?.GameConfig)
        {
            First.SelectedValue = after.Lobby?.LocalMember.FirstPositionPreference;
            Second.SelectedValue = after.Lobby?.LocalMember.SecondPositionPreference;
        }
        if (fresh) Feedback.Text = "";
        else if (after.Error != null) Feedback.Text = after.Error;
        else if (Feedback.Text == LobbySession.PollError) Feedback.Text = "";
        Update();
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
        var state = session.Current;
        var lobby = state.Lobby;
        bool enabled = state.Ready && !state.Busy && !stop.IsCancellationRequested;
        bool inLobby = enabled && state.Phase == "Lobby" && lobby != null;
        bool searching = state.Phase == "Matchmaking";
        var first = First.SelectedValue as string;
        var second = Second.SelectedValue as string;
        bool changed = lobby?.Positions == true && (first != lobby.LocalMember.FirstPositionPreference || second != lobby.LocalMember.SecondPositionPreference);
        Connection.Text = session.Client == null ? Lang.T("Play.Offline") : Lang.T("Play.Connected");
        State.Foreground = Palette.Brush(state.Phase is "None" or "" ? "Accent.Neutral" : "Accent.Teal");
        State.Text = state.Phase switch
        {
            "Matchmaking" => Lang.T("Play.PhaseSearching"), "ReadyCheck" => Lang.T("Play.PhaseFound"), "ChampSelect" => Lang.T("Play.PhaseChampSelect"),
            "InProgress" => Lang.T("Play.PhaseInGame"), "Lobby" => Lang.T("Play.PhaseInLobby"), "None" or "" => Lang.T("Play.PhaseNoLobby"), _ => state.Phase
        };
        LobbyName.Text = lobby == null ? Lang.T("Play.CurrentLobby") : state.Queues.FirstOrDefault(q => q.Id == lobby.GameConfig.QueueId)?.Label ?? Lang.T("Play.Queue", lobby.GameConfig.QueueId);
        Create.IsEnabled = enabled && state.Phase == "None" && Modes.SelectedItem is PlayQueue { Available: true };
        Leave.IsEnabled = inLobby;
        Roles.Visibility = lobby?.Positions == true && !searching ? Visibility.Visible : Visibility.Collapsed;
        Roles.IsEnabled = inLobby;
        Apply.IsEnabled = inLobby && changed && Lobby.ValidPositions(first, second);
        Find.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
        Find.IsEnabled = inLobby && lobby!.CanSearch && !changed;
        Cancel.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        Cancel.IsEnabled = enabled && searching && lobby?.LocalMember.IsLeader == true;
        // The post-game screens have no lobby to read, so this button does not wait for `ready`.
        bool ending = state.Phase is "WaitingForStats" or "PreEndOfGame" or "EndOfGame";
        SkipEnd.Visibility = ending ? Visibility.Visible : Visibility.Collapsed;
        SkipEnd.IsEnabled = ending && session.Client != null && !state.Busy && !stop.IsCancellationRequested;
        MemberSection.Visibility = inLobby ? Visibility.Visible : Visibility.Collapsed;
        Invite.IsEnabled = InviteName.IsEnabled = InviteTag.IsEnabled = inLobby && lobby?.IsLeader == true;
        var key = lobby == null ? "" : $"{lobby.PartyId}|{lobby.IsLeader}|{string.Join(",", lobby.Members.Select(m => $"{m.SummonerId}:{m.Name}:{m.IsLeader}"))}";
        if (key != membersKey)
        {
            membersKey = key;
            MemberList.ItemsSource = lobby?.Members.Select(member => new MemberRow(member.SummonerId, member.Name,
                member.IsLeader ? Visibility.Visible : Visibility.Collapsed,
                lobby.IsLeader && member.SummonerId != lobby.LocalMember.SummonerId ? Visibility.Visible : Visibility.Collapsed)).ToArray();
        }
        Hint.Text = state.Phase switch
        {
            _ when session.Client == null => Lang.T("Play.HintOpenClient"),
            _ when state.Busy => Lang.T("Play.HintBusy"),
            not ("None" or "Lobby" or "Matchmaking") => Lang.T("Play.HintUnavailable"),
            _ when !state.Ready => Lang.T("Play.HintUpdating"),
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
        if (sender is not Button { IsEnabled: true } || !session.Current.Ready || session.Current.Busy || stop.IsCancellationRequested) return;
        Feedback.Text = "";
        Update();
        string? error = null;
        if (sender == Create && Modes.SelectedItem is PlayQueue mode)
            error = await session.Run(api => api.CreateLobby(mode.Id, stop));
        else if (sender == Leave) error = await session.Run((api, shown) => api.LeaveLobby(shown, stop));
        else if (sender == Find) error = await session.Run((api, shown) => api.FindMatch(shown, stop));
        else if (sender == Cancel) error = await session.Run((api, shown) => api.CancelSearch(shown, stop));
        else if (sender == Invite)
        {
            var tag = InviteTag.Text.Trim();
            error = await session.Run((api, shown) => api.Invite(shown, tag.Length == 0 ? InviteName.Text : $"{InviteName.Text.Trim()}#{tag}", stop));
            if (error == null) InviteName.Text = InviteTag.Text = "";
        }
        else if (sender == Apply && First.SelectedValue is string first && Second.SelectedValue is string second)
            error = await session.Run((api, shown) => api.SetPositions(shown, first, second, stop));
        if (error != null) Feedback.Text = error;
        Update();
    }

    async void SkipEndGame(object sender, RoutedEventArgs e)
    {
        if (session.Client == null || session.Current.Busy || stop.IsCancellationRequested) return;
        var phase = session.Current.Phase;
        Feedback.Text = "";
        Update();
        var error = await session.Run(api => api.SkipEndGame(phase, stop));
        if (error != null) Feedback.Text = error;
        Update();
    }

    async void KickMember(object sender, RoutedEventArgs e) => await Manage(sender, (api, shown, member) => api.Kick(shown, member.SummonerId, stop));

    async void MakeLeader(object sender, RoutedEventArgs e) => await Manage(sender, (api, shown, member) => api.Promote(shown, member.SummonerId, stop));

    async Task Manage(object sender, Func<LeagueClient, Lobby, MemberRow, Task> action)
    {
        if (sender is not FrameworkElement { Tag: MemberRow member } || session.Current.Busy || stop.IsCancellationRequested) return;
        Feedback.Text = "";
        Update();
        var error = await session.Run((api, shown) => action(api, shown, member));
        if (error != null) Feedback.Text = error;
        Update();
    }
}
