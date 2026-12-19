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
        // Redraws the current draft; the client poll refreshes the idle messages on its own.
        Lang.Changed += () => { FillShards(); if (session != null) ShowDraft(session); };
        Results.ItemsSource = champions;
        var shards = new[] { ShardA, ShardB, ShardC };
        FillShards();
        foreach (var shard in shards) shard.SelectionChanged += (_, _) => Buttons();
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
                        Idle(phase, Lang.T("Draft.MatchFoundHint"));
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
                        Idle(Lang.T("Draft.ClientUnavailable"), LeagueClient.StorageWarning);
                        return;
                    }
                    Idle(Lang.T("Draft.ClientUnavailable"), ex switch
                    {
                        UnauthorizedAccessException => Lang.T("Draft.SessionUnreadable"),
                        HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => Lang.T("Draft.CertificateFailed"),
                        HttpRequestException { StatusCode: not null } err => Lang.T("Draft.ClientHttp", (int)err.StatusCode),
                        _ => Lang.T("Draft.OpenClientCode")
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
            "None" => Lang.T("Draft.Connected"), "Matchmaking" => Lang.T("Draft.SearchingMatch"),
            "ReadyCheck" => Lang.T("Draft.MatchFound"), "InProgress" => Lang.T("Draft.GameInProgress"), "Lobby" => Lang.T("Play.PhaseInLobby"), "ChampSelect" => Lang.T("Play.PhaseChampSelect"), _ => Lang.T("Phase.Other")
        };
        Hint.Text = hint;
        TimeLeft.Text = "";
    }

    void Ready(ReadyCheck state)
    {
        if (!ShowInvitation || !state.Pending)
        {
            ClosePopup();
            PhaseLabel.Text = Lang.T("Draft.MatchFoundResponse", state.PlayerResponse);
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
                Feedback.Text = accept ? Lang.T("Draft.MatchAccepted") : Lang.T("Draft.MatchDeclined");
            });
            if (popup != window) return;
            if (sent) ClosePopup();
            else window.Message.Text = Lang.T("Draft.ConfirmFailed");
        };
        window.Show();
    }

    Row TeamRow(DraftPlayer p, int local, bool ally)
    {
        var id = ally && p.ChampionId == 0 ? p.ChampionPickIntent : p.ChampionId;
        var entry = Loadout.Champions.GetValueOrDefault(id);
        string role = !ally ? Lang.T("Draft.Opponent") : string.IsNullOrWhiteSpace(p.AssignedPosition) ? Lang.T("Draft.Unassigned") : Meta.LaneLabel(p.AssignedPosition);
        return new Row(id, entry?.Name ?? (id > 0 ? Lang.T("Draft.ChampionId", id) : Lang.T("Draft.NotSelected")),
            (ally && p.CellId == local ? Lang.T("Draft.YouPrefix") : "") + role + (id > 0 && p.ChampionId == 0 ? Lang.T("Draft.Hover") : ""), entry,
            id > 0 && session != null ? History?.DamageSplit(id, session.QueueId) ?? "" : "");
    }

    // Rebuilt on language change; chosen shards are kept by id.
    void FillShards()
    {
        var shards = new[] { ShardA, ShardB, ShardC };
        for (var i = 0; i < shards.Length; i++)
        {
            var selected = shards[i].SelectedValue;
            shards[i].ItemsSource = Loadout.Shards[i];
            if (selected != null) shards[i].SelectedValue = selected;
            else shards[i].SelectedIndex = 0;
        }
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
        PhaseLabel.Text = current.Turn == null ? Lang.T("Draft.ChampionSelectPhase", current.Timer.Phase) : Lang.T("Draft.YourTurn", Lang.T(current.Turn.Type == "ban" ? "Draft.TurnBan" : "Draft.TurnPick"));
        TimeLeft.Text = Lang.T("Draft.TimerSeconds", Math.Ceiling(Math.Max(0, current.Timer.AdjustedTimeLeftInPhase) / 1000.0));
        ShowSpecial(current);
        Enemies.ItemsSource = current.TheirTeam.Select(p => TeamRow(p, current.LocalPlayerCellId, false)).ToArray();
        Banned.Text = string.Join(", ", current.Banned.Select(id => Loadout.Champions.GetValueOrDefault(id)?.Name ?? id.ToString()));
        if (Banned.Text.Length == 0) Banned.Text = Lang.T("Draft.NoneYet");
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
        BuildTitle.Text = entry == null ? Lang.T("Draft.SavedBuilds") : Lang.T("Draft.Import", entry.Name);
        var old = (Build.SelectedItem as PlayerBuild)?.Name;
        try
        {
            var builds = entry == null ? [] : PlayerBuild.Read(GuidePane.BuildFile).Where(b => b.Champion == entry.Id).ToArray();
            if (suggestion?.Id == id && session.Locked) builds = Loadout.PreferSaved(builds, suggestion.Build);
            Build.ItemsSource = builds;
            Build.SelectedItem = builds.FirstOrDefault(b => b.Name == old) ?? builds.FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Build.ItemsSource = null;
            Feedback.Text = Lang.T("Draft.SavedBuildsUnreadable");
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
        ItemNames.Text = build == null ? Lang.T("Draft.SelectChampionWithBuild") : "";
        RuneNames.Text = build == null ? Lang.T("Draft.NoBuildSelected") : build.Primary == "" ? Lang.T("Draft.NoRecommendedRunes") : "";
        Buttons();
    }

    void Buttons()
    {
        var turn = session?.Turn;
        bool active = !busy && session?.Active == true;
        MayhemSource.IsEnabled = !busy;
        Allies.IsEnabled = Bench.IsEnabled = Offers.IsEnabled = active;
        bool canChoose = active && session?.Subset == false && turn != null && SelectedRow != null && !session!.Banned.Contains(SelectedRow.Id);
        Selection.Text = SelectedRow?.Title ?? Lang.T("Draft.ChooseChampion");
        Pick.IsEnabled = canChoose && turn!.Type == "pick";
        Commit.Content = turn?.Type == "ban" ? Lang.T("Draft.Ban") : Lang.T("Draft.LockIn");
        Commit.IsEnabled = canChoose && (turn!.Type == "ban" || turn.ChampionId == SelectedRow!.Id);
        ActionHint.Text = turn?.Type switch
        {
            "ban" => Lang.T("Draft.ConfirmBan"),
            "pick" => Lang.T("Draft.PickHint"),
            _ => Lang.T("Draft.WaitTurn")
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
        Feedback.Text = Lang.T("Draft.CheckingClient");
        await gate.WaitAsync();
        try
        {
            if (stop.IsCancellationRequested || expected == null || client != expected) { Feedback.Text = Lang.T("Draft.ClientChanged"); return; }
            await action(expected);
        }
        catch (InvalidOperationException ex) { Feedback.Text = ex.Message; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or OperationCanceledException or JsonException)
        {
            Feedback.Text = LeagueClient.CorruptStorage(ex) ? LeagueClient.StorageWarning :
                Lang.T("Draft.ActionFailed");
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
                Feedback.Text = Lang.T("Draft.Hovering", choice.Title);
            });
            return;
        }
        var firstSpell = SpellA.SelectedValue;
        var secondSpell = SpellB.SelectedValue;
        int[] shards = sender == AddPage ? [(int)ShardA.SelectedValue, (int)ShardB.SelectedValue, (int)ShardC.SelectedValue] : [];
        var prompt = sender == Commit ? Lang.T("Draft.CommitPrompt", Commit.Content, choice?.Title) :
            sender == AddItems ? Lang.T("Draft.CreateItemSetPrompt", build?.Name) :
            sender == AddPage ? Lang.T("Draft.CreateRunePagePrompt", build?.Name) :
            Lang.T("Draft.ApplySpellsPrompt", SpellA.Text, SpellB.Text);
        if (MessageBox.Show(Window.GetWindow(this), prompt, "Rift Live", MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await Run(async api =>
        {
            if (sender == Commit && choice != null)
            {
                await api.Choose(shown, choice.Id, true, stop);
                Feedback.Text = Lang.T("Draft.ChooseResult", choice.Title, Lang.T(shown.Turn?.Type == "ban" ? "Draft.BannedResult" : "Draft.LockedResult"));
            }
            else if (sender == ApplySpells && firstSpell is int a && secondSpell is int b)
            {
                await api.SetSpells(shown, a, b, stop);
                Feedback.Text = Lang.T("Draft.SpellsApplied");
            }
            else if (sender == AddPage && build != null)
            {
                await api.CreatePage(shown, build, shards, stop);
                Feedback.Text = Lang.T("Draft.RunePageCreated");
            }
            else if (sender == AddItems && build != null)
            {
                var current = await api.Refresh(shown, stop);
                Loadout.AddItems(RiotSettings.LeagueFolder() ?? throw new IOException(), current, build);
                Feedback.Text = Lang.T("Draft.ItemFileAdded");
            }
        });
    }
}
