using System.IO;
using System.Net.Http;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace RiftLive;

public partial class DraftPane : UserControl
{
    readonly SemaphoreSlim gate = new(1);
    CancellationToken stop;
    LeagueClient? client;
    ReadyWindow? popup;
    ReadyCheck? notified;
    bool busy;
    DraftSession? session;
    int buildChampion;
    public bool InSelect => session != null;
    public bool FocusEnabled => FocusDraft.IsChecked == true;
    public event Action<DraftSession>? DraftUpdated;
    public event Action<string, LeagueClient>? PhaseChanged;
    public event Action<LeagueClient?, string>? ClientPolled;
    string lastPhase = "";
    public History? History { get; set; }
    record Row(int Id, string Title, string Hint, GuideEntry? Entry, string Damage = "");
    Row? SelectedRow => Results.SelectedItem as Row;
    readonly Row[] champions = Loadout.Champions.Select(c => new Row(c.Key, c.Value.Name, c.Value.Summary, c.Value))
        .OrderBy(c => c.Title).ToArray();

    public DraftPane()
    {
        InitializeComponent();
        Results.ItemsSource = champions;
        var shards = new[] { ShardA, ShardB, ShardC };
        for (var i = 0; i < shards.Length; i++)
        {
            shards[i].ItemsSource = Loadout.Shards[i];
            shards[i].SelectedIndex = 0;
            shards[i].SelectionChanged += (_, _) => Buttons();
        }
        SpellA.ItemsSource = SpellB.ItemsSource = Loadout.Spells.Select(s =>
            new { s.Key, Option = s.Value, Loadout.Spell(s.Key).Portrait }).ToArray();
        Advice.Use += SelectRecommendation;
        SpellA.SelectionChanged += (_, _) => Buttons();
        SpellB.SelectionChanged += (_, _) => Buttons();
        IsVisibleChanged += (_, _) => { if (IsVisible && InSelect) ShowBuilds(true); };
    }

    bool showInvitation = true;
    public bool ShowInvitation
    {
        get => showInvitation;
        set
        {
            showInvitation = value;
            if (!value) { ClosePopup(); notified = null; }
        }
    }

    public void ClosePopup()
    {
        popup?.Close();
        popup = null;
    }

    public async Task StartAsync(X509Certificate2 root, CancellationToken token)
    {
        stop = token;
        HttpClient? http = null;
        try
        {
            while (!token.IsCancellationRequested)
            {
                await gate.WaitAsync(token);
                try
                {
                    http ??= LeagueClient.Connect(root);
                    client ??= new LeagueClient(http);
                    var phase = await client.Phase(token);
                    ClientPolled?.Invoke(client, phase);
                    if (phase != lastPhase)
                    {
                        lastPhase = phase;
                        PhaseChanged?.Invoke(phase, client);
                    }
                    if (phase != "ReadyCheck") { notified = null; ClosePopup(); }
                    if (phase == "ChampSelect") ShowDraft(await client.Session(token));
                    else
                    {
                        Idle(phase, "A match found popup will appear automatically. Champion Select opens as soon as the draft starts.");
                        if (phase == "ReadyCheck" && ShowInvitation) Ready(await client.GetReady(token));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or JsonException or OperationCanceledException)
                {
                    http?.Dispose();
                    http = null;
                    client = null;
                    lastPhase = "";
                    ClientPolled?.Invoke(null, "");
                    ClosePopup();
                    notified = null;
                    if (LeagueClient.CorruptStorage(ex))
                    {
                        Idle("Client unavailable", LeagueClient.StorageWarning);
                        return;
                    }
                    Idle("Client unavailable", ex switch
                    {
                        UnauthorizedAccessException => "Rift Live cannot read the client session. Use the same Windows account as League.",
                        HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => "Cannot verify the local League certificate. Use League Client directly.",
                        HttpRequestException { StatusCode: not null } err => $"League Client returned HTTP {(int)err.StatusCode}. Retrying…",
                        _ => "Open League Client on this PC. Rift Live will reconnect automatically. No developer key needed."
                    });
                }
                finally { gate.Release(); }
                await Task.Delay(client == null ? 3500 : 900, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { http?.Dispose(); }
    }

    void Idle(string phase, string hint)
    {
        if (InSelect)
        {
            Feedback.Text = "";
            Advice.Clear();
            suggestion = null;
            adviceKey = null;
        }
        session = null;
        tierKey = null;
        MayhemSource.Visibility = Visibility.Collapsed;
        TierSource.Text = "";
        Board.Visibility = Visibility.Collapsed;
        Waiting.Visibility = Visibility.Visible;
        PhaseLabel.Text = phase switch
        {
            "None" => "League Client connected", "Matchmaking" => "Searching for a match",
            "ReadyCheck" => "Match found", "InProgress" => "Game in progress", _ => phase
        };
        Hint.Text = hint;
        TimeLeft.Text = "";
    }

    void Ready(ReadyCheck state)
    {
        if (!ShowInvitation || !state.Pending)
        {
            ClosePopup();
            PhaseLabel.Text = $"Match found · {state.PlayerResponse}";
            return;
        }
        if (stop.IsCancellationRequested) return;
        if (notified?.SameInvitation(state) == true)
        {
            notified = state;
            return;
        }
        ClosePopup();
        notified = state;
        var window = popup = new ReadyWindow();
        window.Closed += (_, _) => { if (popup == window) popup = null; };
        window.Answer += async accept =>
        {
            bool sent = false;
            await Run(async api =>
            {
                if (popup != window) return;
                await api.Respond(notified ?? state, accept, stop);
                sent = true;
                Feedback.Text = accept ? "Match accepted." : "Match declined.";
            });
            if (popup != window) return;
            if (sent) ClosePopup();
            else window.Message.Text = "Unable to confirm. Check League Client now.";
        };
        window.Show();
    }

    Row TeamRow(DraftPlayer p, int local, bool ally)
    {
        var id = ally && p.ChampionId == 0 ? p.ChampionPickIntent : p.ChampionId;
        var entry = Loadout.Champions.GetValueOrDefault(id);
        string role = !ally ? "Opponent" : string.IsNullOrWhiteSpace(p.AssignedPosition) ? "Unassigned" : p.AssignedPosition;
        return new Row(id, entry?.Name ?? (id > 0 ? $"Champion {id}" : "Not selected"),
            (ally && p.CellId == local ? "You · " : "") + role + (id > 0 && p.ChampionId == 0 ? " · hover" : ""), entry,
            id > 0 && session != null ? History?.DamageSplit(id, session.QueueId) ?? "" : "");
    }

    public void ShowDraft(DraftSession current)
    {
        var previous = session;
        var first = previous == null || previous.GameId != current.GameId;
        session = current;
        if (first)
        {
            Feedback.Text = "";
            Query.Clear();
            Results.SelectedItem = null;
            buildChampion = -1;
        }
        if (previous?.Turn?.Type != current.Turn?.Type) Results.SelectedItem = null;
        Waiting.Visibility = Visibility.Collapsed;
        Board.Visibility = Visibility.Visible;
        PhaseLabel.Text = current.Turn == null ? $"Champion Select · {current.Timer.Phase}" : $"Your turn to {current.Turn.Type}";
        TimeLeft.Text = $"{Math.Ceiling(Math.Max(0, current.Timer.AdjustedTimeLeftInPhase) / 1000.0)}s";
        ShowSpecial(current);
        Enemies.ItemsSource = current.TheirTeam.Select(p => TeamRow(p, current.LocalPlayerCellId, false)).ToArray();
        Banned.Text = string.Join(", ", current.Banned.Select(id => Loadout.Champions.GetValueOrDefault(id)?.Name ?? id.ToString()));
        if (Banned.Text.Length == 0) Banned.Text = "None yet";
        if (first || previous?.Me?.Spell1Id != current.Me?.Spell1Id) SpellA.SelectedValue = current.Me?.Spell1Id;
        if (first || previous?.Me?.Spell2Id != current.Me?.Spell2Id) SpellB.SelectedValue = current.Me?.Spell2Id;
        ShowBuilds();
        Buttons();
        DraftUpdated?.Invoke(current);
    }

    void Filter(object sender, TextChangedEventArgs e)
    {
        Results.ItemsSource = champions.Where(c => c.Title.Contains(Query.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    void Selected(object sender, SelectionChangedEventArgs e)
    {
        ShowBuilds();
        Buttons();
    }

    void ShowBuilds(bool reload = false)
    {
        if (session == null) return;
        var me = session.Me;
        var id = me?.ChampionId > 0 ? me.ChampionId : SelectedRow?.Id ?? me?.ChampionPickIntent ?? 0;
        if (!reload && buildChampion == id) return;
        buildChampion = id;
        var entry = Loadout.Champions.GetValueOrDefault(id);
        BuildTitle.Text = entry == null ? "Saved builds" : $"{entry.Name} · import";
        var old = (Build.SelectedItem as PlayerBuild)?.Name;
        try
        {
            var builds = entry == null ? [] : PlayerBuild.Read(GuidePane.BuildFile).Where(b => b.Champion == entry.Id).ToArray();
            if (suggestion?.Id == id && session.Locked) builds = [suggestion.Build, ..builds];
            Build.ItemsSource = builds;
            Build.SelectedItem = builds.FirstOrDefault(b => b.Name == old) ?? builds.FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Build.ItemsSource = null;
            Feedback.Text = "Could not read your saved builds.";
        }
        BuildChanged();
    }

    void BuildChanged(object? sender = null, SelectionChangedEventArgs? e = null)
    {
        var build = Build.SelectedItem as PlayerBuild;
        if (build != null && suggestion is { } data && build.Name == data.Build.Name && data.Perks.Length == 9)
        {
            ShardA.SelectedValue = data.Perks[6];
            ShardB.SelectedValue = data.Perks[7];
            ShardC.SelectedValue = data.Perks[8];
        }
        ItemIcons.ItemsSource = build == null ? null : Loadout.Icons(build.Items);
        RuneIcons.ItemsSource = build?.Primary is null or "" ? null : Loadout.Icons(build.Runes);
        ItemNames.Text = build == null ? "Select a champion with a saved build" : "";
        RuneNames.Text = build == null ? "No build selected" : build.Primary == "" ? "No recommended runes for this build" : "";
        Buttons();
    }

    void Buttons()
    {
        var turn = session?.Turn;
        bool active = !busy && session?.Active == true;
        MayhemSource.IsEnabled = !busy;
        Allies.IsEnabled = Bench.IsEnabled = Offers.IsEnabled = active;
        bool canChoose = active && session?.Subset == false && turn != null && SelectedRow != null && !session!.Banned.Contains(SelectedRow.Id);
        Selection.Text = SelectedRow?.Title ?? "Choose a champion";
        Pick.IsEnabled = canChoose && turn!.Type == "pick";
        Commit.Content = turn?.Type == "ban" ? "Ban" : "Lock in";
        Commit.IsEnabled = canChoose && (turn!.Type == "ban" || turn.ChampionId == SelectedRow!.Id);
        ActionHint.Text = turn?.Type switch
        {
            "ban" => "Confirm a ban before the timer ends.",
            "pick" => "Pick to hover. Lock in verifies your choice again.",
            _ => "Waiting for your turn. Use League for special modes."
        };
        AutoItems.IsEnabled = AutoRunes.IsEnabled = AutoSpells.IsEnabled = !busy;
        bool canImport = active && Build.SelectedItem != null && session!.Me!.ChampionId == buildChampion && buildChampion > 0;
        var build = Build.SelectedItem as PlayerBuild;
        AddPage.IsEnabled = canImport && session!.Source != "classic" && !string.IsNullOrEmpty(build?.Primary) && ShardA.SelectedValue is int && ShardB.SelectedValue is int && ShardC.SelectedValue is int;
        AddItems.IsEnabled = canImport && session!.Source != "classic" && build!.Items.Any(i => !string.IsNullOrEmpty(i));
        ApplySpells.IsEnabled = active && SpellA.SelectedIndex >= 0 && SpellB.SelectedIndex >= 0 && !Equals(SpellA.SelectedValue, SpellB.SelectedValue);
    }

    async Task Run(Func<LeagueClient, Task> action)
    {
        if (busy || stop.IsCancellationRequested) return;
        busy = true;
        Buttons();
        var expected = client;
        Feedback.Text = "Checking League Client…";
        await gate.WaitAsync();
        try
        {
            if (stop.IsCancellationRequested || expected == null || client != expected) { Feedback.Text = "Client changed. Retry in League."; return; }
            await action(expected);
        }
        catch (InvalidOperationException ex) { Feedback.Text = ex.Message; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or OperationCanceledException or JsonException)
        {
            Feedback.Text = LeagueClient.CorruptStorage(ex) ? LeagueClient.StorageWarning :
                "Could not confirm the action. Check League Client before trying again.";
        }
        finally
        {
            gate.Release();
            busy = false;
            Buttons();
        }
    }

    async void Act(object sender, RoutedEventArgs e)
    {
        if (session is not { Active: true } shown || busy || sender is not Button { IsEnabled: true }) return;
        var choice = SelectedRow;
        var build = Build.SelectedItem as PlayerBuild;
        if (sender == Pick && choice != null)
        {
            await Run(async api =>
            {
                await api.Choose(shown, choice.Id, false, stop);
                Feedback.Text = $"Hovering {choice.Title}. Not locked in.";
            });
            return;
        }
        var firstSpell = SpellA.SelectedValue;
        var secondSpell = SpellB.SelectedValue;
        int[] shards = sender == AddPage ? [(int)ShardA.SelectedValue, (int)ShardB.SelectedValue, (int)ShardC.SelectedValue] : [];
        var prompt = sender == Commit ? $"{Commit.Content} {choice?.Title}? This cannot be undone." :
            sender == AddItems ? $"Create a new League item set for {build?.Name}? Existing sets will not be replaced." :
            sender == AddPage ? $"Create and activate a new rune page for {build?.Name}? This uses a free page slot." :
            $"Apply {SpellA.Text} and {SpellB.Text} to this champion select?";
        if (MessageBox.Show(Window.GetWindow(this), prompt, "Rift Live", MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await Run(async api =>
        {
            if (sender == Commit && choice != null)
            {
                await api.Choose(shown, choice.Id, true, stop);
                Feedback.Text = $"{choice.Title} · {(shown.Turn?.Type == "ban" ? "banned" : "locked in")}.";
            }
            else if (sender == ApplySpells && firstSpell is int a && secondSpell is int b)
            {
                await api.SetSpells(shown, a, b, stop);
                Feedback.Text = "Spells applied.";
            }
            else if (sender == AddPage && build != null)
            {
                await api.CreatePage(shown, build, shards, stop);
                Feedback.Text = "Rune page created.";
            }
            else if (sender == AddItems && build != null)
            {
                var current = await api.Refresh(shown, stop);
                Loadout.AddItems(RiotSettings.LeagueFolder() ?? throw new IOException(), current, build);
                Feedback.Text = "Item file added. Check the in-game shop for availability.";
            }
        });
    }
}
