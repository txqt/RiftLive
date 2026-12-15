using System.IO;
using System.Net.Http;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;

namespace RiftLive;

public class App : Application
{
    [STAThread]
    public static void Main() => new App().Run(new MainWindow(Preferences.FilePath));

    public static string Read(string resource)
    {
        using var reader = new StreamReader(GetResourceStream(
            new Uri($"/RiftLive;component/{resource}", UriKind.Relative)).Stream);
        return reader.ReadToEnd();
    }
}

public partial class MainWindow : Window
{
    readonly CancellationTokenSource stop = new();
    readonly Overlay overlay;
    readonly System.Windows.Threading.DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    MatchTracker tracker = new();
    bool preview;
    string waitingMessage = DefaultMessage;
    const string DefaultMessage = "Start a match on this PC to track your stats and see both teams side by side.";

    public MainWindow(string? preferences = null)
    {
        InitializeComponent();
        overlay = new Overlay(this);
        toastTimer.Tick += (_, _) => { toastTimer.Stop(); ToastPanel.Visibility = Visibility.Collapsed; };
        Waiting.DataContext = Match.Parse(App.Read("demo.json"));
        PreviewKeyDown += FindKey;
        foreach (var (setting, original) in new[] { (FocusSetting, Draft.FocusDraft), (ItemSetting, Draft.AutoItems),
            (RuneSetting, Draft.AutoRunes), (SpellSetting, Draft.AutoSpells) })
        {
            setting.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
                new System.Windows.Data.Binding("IsChecked") { Source = original, Mode = System.Windows.Data.BindingMode.TwoWay });
            setting.SetBinding(IsEnabledProperty, new System.Windows.Data.Binding("IsEnabled") { Source = original });
        }
        PopupSetting.Unchecked += (_, _) => Draft.ShowInvitation = false;
        PopupSetting.Checked += (_, _) => Draft.ShowInvitation = true;
        Configure(preferences);
        LibraryTab.Checked += (_, _) => Guide.ShowBuilds(false);
        BuildTab.Checked += (_, _) => Guide.ShowBuilds(true);
        foreach (var tab in new[] { LibraryTab, BuildTab })
        {
            tab.Checked += (_, _) => Guide.Visibility = Visibility.Visible;
            tab.Unchecked += (_, _) => Guide.Visibility = Visibility.Collapsed;
        }
        Draft.PhaseChanged += PhaseChanged;
        Draft.ClientPolled += (api, phase) =>
        {
            LookupPane.Connect(api);
            if (api == null && connected != null)
            {
                phaseWork?.Cancel();
                ResetSession(null);
            }
            if (PlayTab.IsChecked == true) _ = Play.Poll(api, phase, stop.Token);
        };
        PlayTab.Unchecked += (_, _) => Play.Reset();
        Overview.Checked += (_, _) => ShowResult();
        StatsTab.Checked += (_, _) => ShowResult();
        Snapshot.Checked += (_, _) => ShowResult();
        long entered = -1, focused = -1;
        Draft.DraftUpdated += frame =>
        {
            if (frame.GameId != entered)
            {
                entered = frame.GameId;
                if (preview) Display(null);
                Status.Text = "Champion Select";
                Status.Foreground = (Brush)Resources["Mint"];
            }
            if (focused == frame.GameId || frame.GameId <= 0 || frame.IsSpectating ||
                FocusOnLock.IsChecked == true && !frame.Locked) return;
            focused = frame.GameId;
            if (!Draft.FocusEnabled) return;
            Settings.Visibility = FindPanel.Visibility = Visibility.Collapsed;
            DraftTab.IsChecked = true;
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        };
        Display(null);
        ContentRendered += Start;
        Closed += (_, _) =>
        {
            overlay.Close();
            stop.Cancel();
            phaseWork?.Cancel();
            LiveAdvice.Clear();
            Draft.ClosePopup();
            LookupPane.Stop();
        };
    }

    void OpenSettings(object sender, RoutedEventArgs e)
    {
        FindPanel.Visibility = Visibility.Collapsed;
        Settings.Visibility = Settings.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    }

    void OpenFind(object sender, RoutedEventArgs e)
    {
        Settings.Visibility = Visibility.Collapsed;
        FindPanel.Visibility = Visibility.Visible;
        Find.Focus();
        Find.SelectAll();
    }

    record Hit(string Label, GuideEntry? Entry);
    void FindKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.K && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control)
        {
            OpenFind(this, e);
        }
        else if (e.Key == System.Windows.Input.Key.Escape && Settings.Visibility == Visibility.Visible)
            Settings.Visibility = Visibility.Collapsed;
        else if (FindPanel.Visibility != Visibility.Visible) return;
        else if (e.Key == System.Windows.Input.Key.Escape) FindPanel.Visibility = Visibility.Collapsed;
        else if (e.Key == System.Windows.Input.Key.Enter) OpenHit(sender, e);
        else if (e.Key is System.Windows.Input.Key.Up or System.Windows.Input.Key.Down && Hits.Items.Count > 0)
        {
            Hits.SelectedIndex = Math.Clamp(Hits.SelectedIndex + (e.Key == System.Windows.Input.Key.Up ? -1 : 1), 0, Hits.Items.Count - 1);
            Hits.ScrollIntoView(Hits.SelectedItem);
        }
        else return;
        e.Handled = true;
    }

    void FindChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        string text = Find.Text.Trim();
        Hits.ItemsSource = text.Contains('#') ? new[] { new Hit("Profile  /  " + text, null) } :
            GuidePane.Catalog.Where(x => x.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).Take(12)
                .Select(x => new Hit(x.Kind + "  /  " + x.Name, x)).ToArray();
        if (Hits.Items.Count > 0) Hits.SelectedIndex = 0;
    }

    void OpenHit(object sender, RoutedEventArgs e)
    {
        if (Hits.SelectedItem is not Hit hit) return;
        if (hit.Entry == null && !LookupPane.SearchBar.IsEnabled) return;
        FindPanel.Visibility = Visibility.Collapsed;
        if (hit.Entry == null)
        {
            ProfileTab.IsChecked = true;
            LookupPane.PrepareLookup(Find.Text.Trim());
        }
        else
        {
            LibraryTab.IsChecked = true;
            Guide.Kind.SelectedItem = hit.Entry.Kind;
            Guide.Query.Text = hit.Entry.Name;
            Guide.Results.SelectedItem = hit.Entry;
        }
    }

    async void Start(object? sender, EventArgs e)
    {
        ContentRendered -= Start;
        using var root = X509Certificate2.CreateFromPem(App.Read("riotgames.pem"));
        using var client = LeagueClient.LocalHttp(root);
        _ = Draft.StartAsync(root, stop.Token);

        try
        {
            while (!stop.IsCancellationRequested)
            {
                Match? match = null;
                waitingMessage = DefaultMessage;
                try
                {
                    var requestedRoster = roster;
                    var data = await client.GetStringAsync("https://127.0.0.1:2999/liveclientdata/allgamedata", stop.Token);
                    if (requestedRoster != roster) continue;
                    match = Match.Parse(data, roster?.Squads);
                }
                catch (HttpRequestException ex)
                {
                    if (ex.HttpRequestError == HttpRequestError.SecureConnectionError)
                        waitingMessage = "Could not verify the game certificate. Check your system clock and game installation.";
                    else if (ex.StatusCode != null)
                        waitingMessage = $"The game client returned HTTP {(int)ex.StatusCode}. Retrying automatically.";
                }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
                catch (JsonException) { waitingMessage = "Waiting for complete player data from the game client."; }
                catch (NotSupportedException ex) { waitingMessage = ex.Message; }

                if (match != null && roster != null) match = Enrich(match, roster);
                if (tracker.Observe(match) is Recap recap)
                {
                    RecapView.DataContext = recap;
                    if (Official.DataContext == null) Snapshot.IsChecked = true;
                    ShowPendingSnapshot();
                    ShowResult();
                }
                if (!preview || match != null) Display(match);
                await Task.Delay(match == null ? 2500 : 1000, stop.Token);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    CancellationTokenSource? phaseWork;
    LeagueClient? connected;
    Roster? roster;
    (long, int) liveGuide;
    long endedGame;
    string[] party = [];

    async Task RecordRankedResult(LeagueClient api, long gameId)
    {
        try { await LocalProfile.RecordLp(api, gameId, ProfilePane.LpFolder, stop.Token); }
        catch (Exception ex) when (History.Missing(ex) || ex is IOException or UnauthorizedAccessException)
        {
            if (connected == api && !stop.IsCancellationRequested)
                LookupPane.Feedback.Text = "Could not confirm LP history. Refresh My League to retry.";
        }
    }

    void ResetSession(LeagueClient? api)
    {
        connected = api;
        roster = null;
        party = [];
        endedGame = 0;
        tracker = new();
        RecapView.DataContext = null;
        Draft.History = api == null ? null : new History(api);
        Recent.ItemsSource = null;
        Official.DataContext = null;
        ShowResult();
    }

    async void PhaseChanged(string phase, LeagueClient api)
    {
        phaseWork?.Cancel();
        phaseWork?.Dispose();
        phaseWork = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        var token = phaseWork.Token;
        if (phase != "InProgress") overlay.Update(null);
        if (connected != api) ResetSession(api);
        var history = Draft.History!;
        if (phase != "InProgress")
        {
            if (roster?.GameId > 0)
            {
                endedGame = roster.GameId;
                if (roster.QueueId is 420 or 440) _ = RecordRankedResult(api, endedGame);
                history.Ranks[endedGame] = roster.Ranks;
                ShowPendingSnapshot();
            }
            roster = null;
            liveGuide = default;
            LiveAdvice.Clear();
            LoadingAdvice.Clear();
        }
        try
        {
            if (phase is "None" or "Lobby" or "EndOfGame" or "Matchmaking") party = [];
            if (phase is "Matchmaking" or "ReadyCheck")
            {
                var group = await Roster.PartyIds(api, token);
                if (!token.IsCancellationRequested) party = group;
                return;
            }
            if (phase == "InProgress")
            {
                endedGame = 0;
                roster = new Roster();
                if (DraftTab.IsChecked == true || PlayTab.IsChecked == true) LiveTab.IsChecked = true;
                await roster.Load(api, party, token);
                token.ThrowIfCancellationRequested();
            }
            if (phase == "ChampSelect") return;
            // A verified result can arrive before EndOfGame, while the recent list is still stale.
            if (history.Games.Length > 0 && endedGame == 0) return;
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try { await history.Refresh(token, endedGame, roster?.GameId ?? 0); }
                catch (Exception ex) when (endedGame > 0 && History.Missing(ex) && !token.IsCancellationRequested)
                {
                    await Task.Delay(3000, token);
                    continue;
                }
                if (token.IsCancellationRequested) return;
                if (endedGame == 0 || history.Games.FirstOrDefault()?.Game.GameId == endedGame)
                {
                    Recent.ItemsSource = history.Games;
                    Recent.SelectedIndex = history.Games.Length == 0 ? -1 : 0;
                    if (endedGame == 0) return;
                    endedGame = 0;
                    Overview.IsChecked = true;
                    if (LiveTab.IsChecked == true || DraftTab.IsChecked == true) RecapTab.IsChecked = true;
                    return;
                }
                await Task.Delay(3000, token);
            }
        }
        catch (Exception ex) when (History.Missing(ex)) { }
    }

    Match Enrich(Match match, Roster game)
    {
        if (game.Mine > 0 && match.Me != null && match.Me.ChampionId != game.Mine) return match;
        Draft.History?.Support.Observe(game.GameId, game.Mine, match);
        if (match.Me != null && game.GameId > 0 && game.Mine == match.Me.ChampionId && match.Defenses != "" && Draft.History is { } history)
            history.Snapshots[game.GameId] = "Last live sample · " + match.Defenses;
        Team Fill(Team team) => team with
        {
            Players = team.Players.Select(p => p with { Detail = Details(game, p.ChampionId, game.PlayerDetail(p)) }).ToArray(),
            Damage = team.Assigned ? Draft.History?.Estimate(team.Players.Select(p => p.ChampionId), game.QueueId) ?? "" : ""
        };
        if (match.Me is { ChampionId: > 0 } me && game.GameId > 0 && liveGuide != (game.GameId, me.ChampionId))
        {
            liveGuide = (game.GameId, me.ChampionId);
            var mode = Meta.ModeFor(game.QueueId);
            _ = LoadGuide(me.ChampionId, mode, game.QueueId);
        }
        return match with { GameId = game.GameId, Mode = Meta.BotLabel(game.QueueId) ?? match.Mode, Teams = match.Teams.Select(Fill).ToArray() };
    }

    async Task LoadGuide(int champion, string? mode, int queue)
    {
        var advice = await LiveAdvice.Load(champion, mode, "", stop.Token, queue);
        if (!stop.IsCancellationRequested) overlay.ShowAdvice(advice);
    }

    string Details(Roster game, int id, string? detail) => string.Join(" · ", new[] { detail,
        Draft.History?.PlayerStats(id, game.QueueId) }.Where(s => !string.IsNullOrEmpty(s)));

    async Task NameAugments(Result result)
    {
        try
        {
            var names = await Meta.AugmentNames(result.Game.QueueId, stop.Token);
            if (names.Count > 0 && ReferenceEquals(result, Official.DataContext))
                Official.DataContext = result.NamedAugments(names);
        }
        catch (Exception ex) when (AdviceView.Unavailable(ex)) { /* Keep the IDs from League. */ }
    }

    async void SelectGame(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        SupportText.Text = "";
        Official.DataContext = Recent.SelectedItem;
        CopyGame.Content = "Copy summary";
        CopyCard.Content = "Copy image";
        if (Recent.SelectedItem is Result result && result.Game.Participants.Any(p => p.Stats.AugmentIds.Any()))
            _ = NameAugments(result);
        ShowResult();
        if (Recent.SelectedItem is not Result selected || Draft.History is not { } history ||
            !history.Support.Relevant(selected)) return;
        SupportText.Text = "Checking support item timings…";
        try
        {
            var report = await history.Support.Load(selected, stop.Token);
            if (ReferenceEquals(Recent.SelectedItem, selected) && Draft.History == history) SupportText.Text = report;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    void CopyName(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Player player }) return;
        try
        {
            Clipboard.SetText(player.CopyName);
            Toast($"Copied {player.CopyName}");
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            Toast("Could not copy the player name");
        }
    }

    void Toast(string message)
    {
        ToastText.Text = message;
        ToastPanel.Visibility = Visibility.Visible;
        toastTimer.Stop();
        toastTimer.Start();
    }

    void ShowPendingSnapshot()
    {
        if (endedGame <= 0 || LiveTab.IsChecked != true ||
            RecapView.DataContext is not Recap recap || recap.Last.GameId != endedGame) return;
        Snapshot.IsChecked = true;
        RecapTab.IsChecked = true;
    }

    void ShowResult()
    {
        bool live = Snapshot.IsChecked == true;
        bool official = !live && Official.DataContext is Result;
        Official.Visibility = official ? Visibility.Visible : Visibility.Collapsed;
        CopyGame.IsEnabled = official;
        Recent.Visibility = live ? Visibility.Hidden : Visibility.Visible;
        RecapView.Visibility = live && RecapView.DataContext is Recap ? Visibility.Visible : Visibility.Collapsed;
        NoRecap.Visibility = official || RecapView.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        NoRecap.Text = live ? "No live snapshot yet" : "Waiting for League Client match history";
    }

    void CopyResult(object sender, RoutedEventArgs e)
    {
        if (Official.DataContext is not Result result) return;
        try { Clipboard.SetText(result.Share); CopyGame.Content = "Copied"; }
        catch (System.Runtime.InteropServices.COMException) { CopyGame.Content = "Retry copy"; }
    }

    public System.Windows.Media.Imaging.BitmapSource CardImage()
    {
        ShareCard.UpdateLayout();
        var bounds = new Rect(ShareCard.RenderSize);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
            context.DrawRectangle(new VisualBrush(ShareCard), null, bounds);
        var image = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(bounds.Width),
            (int)Math.Ceiling(bounds.Height), 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        return image;
    }

    void CopyImage(object sender, RoutedEventArgs e)
    {
        if (Official.DataContext is not Result || !ShareCard.IsVisible) return;
        try
        {
            Clipboard.SetImage(CardImage());
            CopyCard.Content = "Image copied";
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        { CopyCard.Content = "Retry image"; }
    }

    void TogglePreview(object sender, RoutedEventArgs e) =>
        Display(preview ? null : (Match)Waiting.DataContext, !preview);

    public void Display(Match? match, bool demo = false)
    {
        if (match != null && !demo && (preview || DataContext == null) && DraftTab.IsChecked == true) LiveTab.IsChecked = true;
        preview = demo;
        DataContext = match;
        overlay.Update(demo ? null : match);
        bool loading = match == null && roster is { GameId: > 0, Teams.Length: > 0 };
        Loading.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        Waiting.Visibility = match == null && !loading ? Visibility.Visible : Visibility.Collapsed;
        if (loading && roster is { } current)
        {
            object Side(string label, string color, int[] ids) => new
            {
                Label = label, Color = color, Damage = Draft.History?.Estimate(ids, current.QueueId),
                Picks = ids.Select(id => new { Entry = Loadout.Champions.GetValueOrDefault(id), Info = Details(current, id, current.Details.GetValueOrDefault(id)) })
            };
            LoadingTeams.ItemsSource = current.Teams.Select((team, index) =>
                Side(team.Label, index % 2 == 0 ? "#75B6FF" : "#FF8291", team.Ids)).ToArray();
            if (current.Mine > 0 && LoadingAdvice.Header.Text == "")
                _ = LoadingAdvice.Load(current.Mine, Meta.ModeFor(current.QueueId), "", stop.Token, current.QueueId);
        }
        bool arena = match?.Arena == true;
        ArenaBoard.Visibility = arena ? Visibility.Visible : Visibility.Collapsed;
        StandardBoard.Visibility = arena ? Visibility.Collapsed : Visibility.Visible;
        Dashboard.Visibility = match != null ? Visibility.Visible : Visibility.Collapsed;
        Personal.Visibility = match?.Me == null ? Visibility.Collapsed : Visibility.Visible;
        NoPlayer.Visibility = match != null && match.Me == null ? Visibility.Visible : Visibility.Collapsed;
        ExitDemo.Visibility = demo ? Visibility.Visible : Visibility.Collapsed;
        Message.Text = waitingMessage;
        Status.Text = demo ? "Demo data" : Draft.InSelect ? "Champion Select" : loading ? "Match loading" : match == null ? "Waiting for a match" : "Live match";
        Status.Foreground = demo ? Brushes.Khaki : (Brush)Resources[match == null && !Draft.InSelect ? "Muted" : "Mint"];
    }
}
