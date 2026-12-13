using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace RiftLive;

public partial class PlayPane : UserControl
{
    static readonly PlayQueue[] Examples =
    [
        new(400, "Normal Draft 5v5", "kSummonersRift"), new(420, "Ranked Solo/Duo", "kSummonersRift"),
        new(440, "Ranked Flex", "kSummonersRift"), new(480, "Swiftplay", "kSummonersRift"),
        new(450, "ARAM", "kARAM"), new(2400, "ARAM Mayhem", "kARAM"), new(1750, "Arena", null)
    ];
    static readonly string[] GroupOrder = ["Summoner’s Rift", "ARAM", "LoL Classic", "Arena", "Co-op vs AI", "TFT", "Other"];
    record Group(string Name, PlayQueue[] Modes)
    {
        public string CountLabel => Modes.Length == 1 ? "1 mode" : $"{Modes.Length} modes";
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

    public PlayPane()
    {
        InitializeComponent();
        First.ItemsSource = Second.ItemsSource = new Dictionary<string, string>
        {
            ["TOP"] = "Top", ["JUNGLE"] = "Jungle", ["MIDDLE"] = "Mid", ["BOTTOM"] = "Bot", ["UTILITY"] = "Support"
        };
        Groups.SelectionChanged += (_, _) =>
        {
            var group = Groups.SelectedItem as Group;
            GroupName.Text = group?.Name ?? "No modes available";
            Modes.ItemsSource = group?.Modes;
            Modes.SelectedIndex = group == null ? -1 : 0;
        };
        Modes.SelectionChanged += (_, _) => Update();
        First.SelectionChanged += (_, _) => Update();
        Second.SelectionChanged += (_, _) => Update();
        Reset();
    }

    void ShowModes(PlayQueue[] modes)
    {
        if (queues.SequenceEqual(modes)) return;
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

    const string PollError = "Cannot verify the modes or lobby. Check League Client.";

    void Update()
    {
        bool enabled = ready && !busy && !stop.IsCancellationRequested;
        bool inLobby = enabled && phase == "Lobby" && lobby != null;
        bool searching = phase == "Matchmaking";
        var first = First.SelectedValue as string;
        var second = Second.SelectedValue as string;
        bool changed = lobby?.Positions == true && (first != lobby.LocalMember.FirstPositionPreference || second != lobby.LocalMember.SecondPositionPreference);
        Connection.Text = client == null ? "League Client offline · Preview only" : "League Client connected";
        State.Text = phase switch
        {
            "Matchmaking" => "Searching", "ReadyCheck" => "Match found", "ChampSelect" => "Champion select",
            "InProgress" => "In game", "Lobby" => "In lobby", "None" or "" => "No lobby", _ => phase
        };
        LobbyName.Text = lobby == null ? "Current lobby" : queues.FirstOrDefault(q => q.Id == lobby.GameConfig.QueueId)?.Label ?? $"Queue {lobby.GameConfig.QueueId}";
        Create.IsEnabled = enabled && phase == "None" && Modes.SelectedItem is PlayQueue { Available: true };
        Leave.IsEnabled = inLobby;
        Roles.Visibility = lobby?.Positions == true && !searching ? Visibility.Visible : Visibility.Collapsed;
        Roles.IsEnabled = inLobby;
        Apply.IsEnabled = inLobby && changed && Lobby.ValidPositions(first, second);
        Find.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
        Find.IsEnabled = inLobby && lobby!.CanSearch && !changed;
        Cancel.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        Cancel.IsEnabled = enabled && searching && lobby?.LocalMember.IsLeader == true;
        Hint.Text = phase switch
        {
            _ when client == null => "Open League Client and sign in to see available modes and create a lobby.",
            _ when busy => "Checking League Client…",
            not ("None" or "Lobby" or "Matchmaking") => "Lobby controls are unavailable during this phase.",
            _ when !ready => "Updating lobby…",
            "None" => "Choose a mode, then create a lobby. Matchmaking starts only when you select Find match.",
            "Matchmaking" => "Waiting for a match. Check League Client for queue details.",
            _ when changed => "Choose two different positions and apply them before searching.",
            _ when lobby?.LocalMember.IsLeader == false => "Only the lobby leader can start matchmaking.",
            _ when lobby?.CanSearch == true => "Ready to find a match. Leave this lobby to switch modes.",
            _ when lobby?.GameConfig.ShowQuickPlaySlotSelection == true => "Choose champions and spells in League Client before searching.",
            _ => "Check positions and party requirements in League Client."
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
                else if (sender == Apply && First.SelectedValue is string first && Second.SelectedValue is string second)
                    await api.SetPositions(shown, first, second, stop);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException)
        {
            if (version == revision)
            {
                Feedback.Text = ex is InvalidOperationException and not ObjectDisposedException ? ex.Message : "Action not confirmed. Check League Client before retrying.";
                refreshAt = default;
            }
        }
        finally { busy = ready = false; Update(); }
    }
}
