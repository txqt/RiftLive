using System.IO;
using System.Net.Http;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;

namespace RiftLive;

public class App : Application
{
    // English is the default, also when no window is created (checks use the models directly).
    public App()
    {
        Lang.Apply("en");
        // XAML refers to the colour tokens by StaticResource, so they must be in the application resources.
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/RiftLive;component/Palette.xaml", UriKind.Relative) });
    }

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
    readonly LiveSession live;
    readonly Overlay overlay;
    readonly Aramgg.StaticFeed? feed;
    readonly System.Windows.Threading.DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    MatchTracker tracker = new();
    Match? displayMatch;
    bool displayDemo;
    bool preview;
    bool rebinding;
    // Kept as a factory so the text follows a language change.
    Func<string> waitingMessage = () => DefaultMessage;
    static string DefaultMessage => Lang.T("Shell.DefaultMessage");

    public MainWindow(string? preferences = null)
    {
        // The language must be applied before the XAML loads, so DynamicResource keys resolve.
        try { Lang.Apply(preferences == null ? null : Preferences.Load(preferences).Language); }
        catch (Exception ex) when (Failure.Kind(ex) is FailureKind.Storage or FailureKind.Malformed) { Lang.Apply(null); }
        InitializeComponent();
        live = new LiveSession(stop.Token);
        overlay = new Overlay(this);
        if (preferences == Preferences.FilePath)
        {
            if (Environment.GetCommandLineArgs().Contains("--sync-aramgg") &&
                Environment.GetEnvironmentVariable("ARAMGG_API_KEY") is { Length: > 0 } key)
                _ = Aramgg.Refresh(key, stop.Token);
            else feed = Aramgg.CreateFeed();
        }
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
        // Strings set from code (status, post-game placeholders) refresh when the language changes.
        Lang.Changed += () =>
        {
            Display(displayMatch, displayDemo);
            ShowResult();
            // Re-bind so computed labels (titles, sides, performance, queue names) re-evaluate in the new language.
            if (Official.DataContext is Result result) Official.DataContext = result with { };
            if (RecapView.DataContext is Recap recap) RecapView.DataContext = recap with { };
            if (Recent.ItemsSource is IEnumerable<Result> games)
            {
                var index = Recent.SelectedIndex;
                rebinding = true;
                try
                {
                    Recent.ItemsSource = games.Select(g => g with { }).ToArray();
                    Recent.SelectedIndex = index;
                }
                finally { rebinding = false; }
            }
            if (Recent.SelectedItem is Result selected && Draft.History is { } history && history.Support.Relevant(selected))
                _ = LoadSupport(selected, history);
        };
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
            if (api == null && live.Client != null)
            {
                foreach (var e in live.Reset()) Handle(e);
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
            if (frame.Source == "aram-mayhem") _ = UpdateOverlayData(frame.Me?.ChampionId ?? 0);
            if (frame.GameId != entered)
            {
                entered = frame.GameId;
                if (preview) Display(null);
                Status.Text = Lang.T("Shell.StatusChampionSelect");
                Status.Foreground = Palette.Brush("Accent.Teal");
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
            live.Close();
            LiveAdvice.Clear();
            Draft.ClosePopup();
            LookupPane.Stop();
        };
    }

    void DismissPanel(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        var panel = Settings.Visibility == Visibility.Visible ? Settings : FindPanel;
        if (panel.Visibility != Visibility.Visible) return;
        if (e.OriginalSource is Visual hit ? hit == panel || panel.IsAncestorOf(hit) : panel.IsMouseOver) return;
        panel.Visibility = Visibility.Collapsed;
        e.Handled = true;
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
        Hits.ItemsSource = text.Contains('#') ? new[] { new Hit(Lang.T("Shell.ProfileHit", text), null) } :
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

    async Task UpdateOverlayData(int champion)
    {
        if (feed != null && await feed.Poll(champion, stop.Token) && !stop.IsCancellationRequested)
            overlay.ReloadAugments(champion);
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
                waitingMessage = () => DefaultMessage;
                try
                {
                    var requestedRoster = live.Roster;
                    var data = await client.GetStringAsync("https://127.0.0.1:2999/liveclientdata/allgamedata", stop.Token);
                    if (requestedRoster != live.Roster) continue;
                    match = Match.Parse(data, live.Roster?.Squads);
                }
                catch (HttpRequestException ex)
                {
                    if (ex.HttpRequestError == HttpRequestError.SecureConnectionError)
                        waitingMessage = () => Lang.T("Shell.CertificateFailed");
                    else if (ex.StatusCode != null)
                        waitingMessage = () => Lang.T("Shell.GameHttp", (int)ex.StatusCode);
                }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
                catch (JsonException) { waitingMessage = () => Lang.T("Shell.WaitingPlayerData"); }
                catch (NotSupportedException ex) { var message = ex.Message; waitingMessage = () => message; }

                if (match != null && live.Roster is { } roster) match = Enrich(match, roster);
                if (tracker.Observe(match) is Recap recap)
                {
                    RecapView.DataContext = recap;
                    if (Official.DataContext == null) Snapshot.IsChecked = true;
                    ShowPendingSnapshot(live.EndedGame);
                    ShowResult();
                }
                if (!preview || match != null) Display(match);
                _ = UpdateOverlayData(match?.Mode == "ARAM Mayhem" ? match.Me?.ChampionId ?? 0 : 0);
                await Task.Delay(match == null ? 2500 : 1000, stop.Token);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    (long, int) liveGuide;

    async Task RecordRankedResult(LeagueClient api, long gameId)
    {
        try { await LocalProfile.RecordLp(api, gameId, ProfilePane.LpFolder, stop.Token); }
        catch (Exception ex) when (Failure.Expected(ex))
        {
            if (live.Client == api && !stop.IsCancellationRequested)
                LookupPane.Feedback.Text = Lang.T("Shell.LpHistoryFailed");
        }
    }

    void Handle(LiveEvent e)
    {
        // In the app every continuation is already on the UI thread; this guard covers a check run
        // (or any host) without a dispatcher context, where an await resumes on the thread pool.
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => Handle(e)); return; }
        switch (e)
        {
            case LiveEvent.SessionStarted started:
                tracker = new();
                RecapView.DataContext = null;
                Draft.History = started.Api == null ? null : live.History;
                Recent.ItemsSource = null;
                Official.DataContext = null;
                ShowResult();
                break;
            case LiveEvent.RosterLoaded:
                if (DraftTab.IsChecked == true || PlayTab.IsChecked == true) LiveTab.IsChecked = true;
                break;
            case LiveEvent.MatchEnded ended:
                ShowPendingSnapshot(ended.GameId);
                break;
            case LiveEvent.RankedResult ranked:
                if (live.Client is { } api) _ = RecordRankedResult(api, ranked.GameId);
                break;
            case LiveEvent.HistoryReady ready:
                Recent.ItemsSource = ready.Games;
                Recent.SelectedIndex = ready.Games.Length == 0 ? -1 : 0;
                break;
            case LiveEvent.ResultsReleased:
                Overview.IsChecked = true;
                if (LiveTab.IsChecked == true || DraftTab.IsChecked == true) RecapTab.IsChecked = true;
                break;
        }
    }

    async void PhaseChanged(string phase, LeagueClient api)
    {
        if (phase != "InProgress")
        {
            overlay.Update(null);
            liveGuide = default;
            LiveAdvice.Clear();
            LoadingAdvice.Clear();
        }
        // Connect is synchronous: panes rebind before the first await.
        foreach (var e in live.Connect(api)) Handle(e);
        if (phase == "InProgress") _ = ReadGameLanguage(api);
        else AugmentReader.GameLanguage = null;
        foreach (var e in await live.Apply(phase, api)) Handle(e);
    }

    async Task ReadGameLanguage(LeagueClient api)
    {
        try
        {
            var language = await api.GameLanguage(stop.Token);
            if (api == live.Client && !stop.IsCancellationRequested) AugmentReader.GameLanguage = language;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException or ObjectDisposedException)
        {
            // The bilingual dictionary still works if the client does not expose its locale.
        }
    }

    Match Enrich(Match match, Roster game)
    {
        if (game.Mine > 0 && match.Me != null && match.Me.ChampionId != game.Mine) return match;
        Draft.History?.Support.Observe(game.GameId, game.Mine, match);
        if (match.Me != null && game.GameId > 0 && game.Mine == match.Me.ChampionId && match.Defenses != "" && Draft.History is { } history)
            history.Snapshots[game.GameId] = match.Defenses;
        Team Fill(Team team) => team with
        {
            Players = team.Players.Select(p => p with { Detail = Details(game, p.ChampionId, game.PlayerDetail(p)) }).ToArray(),
            Damage = team.Assigned ? Draft.History?.Stats.Estimate(team.Players.Select(p => p.ChampionId), game.QueueId) ?? "" : ""
        };
        if (match.Me is { ChampionId: > 0 } me && game.GameId > 0 && liveGuide != (game.GameId, me.ChampionId))
        {
            liveGuide = (game.GameId, me.ChampionId);
            var mode = Queues.ModeFor(game.QueueId);
            _ = LoadGuide(me.ChampionId, mode, game.QueueId);
        }
        return match with { GameId = game.GameId, Mode = Queues.BotLabel(game.QueueId) ?? match.Mode, Teams = match.Teams.Select(Fill).ToArray() };
    }

    async Task LoadGuide(int champion, string? mode, int queue)
    {
        var request = liveGuide;
        var advice = await LiveAdvice.Load(champion, mode, "", stop.Token, queue);
        if (!stop.IsCancellationRequested && liveGuide == request) overlay.ShowAdvice(advice);
    }

    string Details(Roster game, int id, string? detail) => string.Join(" · ", new[] { detail,
        Draft.History?.Stats.PlayerStats(id, game.QueueId) }.Where(s => !string.IsNullOrEmpty(s)));

    async Task NameAugments(Result result)
    {
        try
        {
            var names = await Meta.AugmentNames(result.Game.QueueId, stop.Token);
            if (names.Count > 0 && ReferenceEquals(result, Official.DataContext))
                Official.DataContext = result.NamedAugments(names);
        }
        catch (Exception ex) when (Failure.Web(ex)) { /* Keep the IDs from League. */ }
    }

    async void SelectGame(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (rebinding) return;
        SupportText.Text = "";
        Official.DataContext = Recent.SelectedItem;
        CopyGame.Content = Lang.T("Post.CopySummary");
        CopyCard.Content = Lang.T("Post.CopyImage");
        if (Recent.SelectedItem is Result result && result.Game.Participants.Any(p => p.Stats.AugmentIds.Any()))
            _ = NameAugments(result);
        ShowResult();
        if (Recent.SelectedItem is Result selected && Draft.History is { } history) await LoadSupport(selected, history);
    }

    async Task LoadSupport(Result selected, History history)
    {
        if (!history.Support.Relevant(selected)) return;
        SupportText.Text = Lang.T("Shell.CheckingSupport");
        try
        {
            var report = await history.Support.Load(selected, stop.Token);
            if (ReferenceEquals(Recent.SelectedItem, selected) && Draft.History == history) SupportText.Text = report;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    void CopyName(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        var name = (sender as FrameworkElement)?.DataContext switch
        {
            Player player => player.CopyName,
            FinishedPlayer finished => finished.CopyName,
            _ => null
        };
        if (name == null) return;
        try
        {
            Clipboard.SetText(name);
            Toast(Lang.T("Shell.Copied", name));
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            Toast(Lang.T("Shell.CopyFailed"));
        }
    }

    void Toast(string message)
    {
        ToastText.Text = message;
        ToastPanel.Visibility = Visibility.Visible;
        toastTimer.Stop();
        toastTimer.Start();
    }

    void ShowPendingSnapshot(long endedGame)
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
        NoRecap.Text = live ? Lang.T("Post.NoSnapshot") : Lang.T("Post.WaitingHistory");
    }

    void CopyResult(object sender, RoutedEventArgs e)
    {
        if (Official.DataContext is not Result result) return;
        try { Clipboard.SetText(result.Share); CopyGame.Content = Lang.T("Post.Copied"); }
        catch (System.Runtime.InteropServices.COMException) { CopyGame.Content = Lang.T("Post.RetryCopy"); }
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
            CopyCard.Content = Lang.T("Post.ImageCopied");
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        { CopyCard.Content = Lang.T("Post.RetryImage"); }
    }

    void TogglePreview(object sender, RoutedEventArgs e) =>
        Display(preview ? null : (Match)Waiting.DataContext, !preview);

    public void Display(Match? match, bool demo = false)
    {
        displayMatch = match;
        displayDemo = demo;
        if (match != null && !demo && (preview || DataContext == null) && DraftTab.IsChecked == true) LiveTab.IsChecked = true;
        preview = demo;
        DataContext = match;
        overlay.Update(demo ? null : match);
        bool loading = match == null && live.Roster is { GameId: > 0, Teams.Length: > 0 };
        Loading.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        Waiting.Visibility = match == null && !loading ? Visibility.Visible : Visibility.Collapsed;
        if (loading && live.Roster is { } current)
        {
            object Side(string label, string color, int[] ids) => new
            {
                Label = label, Color = color, Damage = Draft.History?.Stats.Estimate(ids, current.QueueId),
                Picks = ids.Select(id => new { Entry = Loadout.Champions.GetValueOrDefault(id), Info = Details(current, id, current.Details.GetValueOrDefault(id)) })
            };
            LoadingTeams.ItemsSource = current.Teams.Select((team, index) =>
                Side(team.Label, index % 2 == 0 ? Palette.Hex("Accent.Blue") : Palette.Hex("Accent.Red"), team.Ids)).ToArray();
            if (current.Mine > 0 && LoadingAdvice.Header.Text == "")
                _ = LoadingAdvice.Load(current.Mine, Queues.ModeFor(current.QueueId), "", stop.Token, current.QueueId);
        }
        bool arena = match?.Arena == true;
        ArenaBoard.Visibility = arena ? Visibility.Visible : Visibility.Collapsed;
        StandardBoard.Visibility = arena ? Visibility.Collapsed : Visibility.Visible;
        Dashboard.Visibility = match != null ? Visibility.Visible : Visibility.Collapsed;
        Personal.Visibility = match?.Me == null ? Visibility.Collapsed : Visibility.Visible;
        NoPlayer.Visibility = match != null && match.Me == null ? Visibility.Visible : Visibility.Collapsed;
        ExitDemo.Visibility = demo ? Visibility.Visible : Visibility.Collapsed;
        Message.Text = waitingMessage();
        Status.Text = demo ? Lang.T("Shell.StatusDemo") : Draft.InSelect ? Lang.T("Shell.StatusChampionSelect") : loading ? Lang.T("Shell.StatusLoading") : match == null ? Lang.T("Shell.StatusWaiting") : Lang.T("Shell.StatusLive");
        Status.Foreground = Palette.Brush(demo ? "Accent.Gold" : match == null && !Draft.InSelect ? "Accent.Neutral" : "Accent.Teal");
    }
}
