using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace RiftLive;

public partial class ProfilePane : UserControl
{
    readonly CancellationTokenSource closing = new();
    readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 4 * 1024 * 1024 };
    readonly RiotApi api;

    public ProfilePane()
    {
        InitializeComponent();
        api = new RiotApi(http);
        var detected = RiotSettings.DetectPlatform();
        Platform.ItemsSource = RiotApi.Regions.Keys;
        Platform.SelectedItem = detected ?? "VN2";
        RegionLabel.Text = detected == null ? "Server" : "Server · auto";
        Platform.SelectionChanged += (_, _) => RegionLabel.Text = "Server";
        FileHint.Text = $"Stored as plain text on this PC: {RiotSettings.KeyFile}";
        IsVisibleChanged += (_, _) => { if (IsVisible && !external) LoadMine(); };
    }

    void OpenMatchDetails(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: RecentGame { Source: { } result } }) return;
        Details.DataContext = result;
        Show(Details);
        Details.ScrollToTop();
        if (result.Game.Participants.Any(p => p.Stats.AugmentIds.Any())) _ = NameAugments(result);
    }

    void Back(object sender, RoutedEventArgs e) => Show(Report);

    // Public, match list and match details share one grid cell: only one may be visible.
    void Show(ScrollViewer? view)
    {
        PublicReport.Visibility = view == PublicReport ? Visibility.Visible : Visibility.Collapsed;
        Details.Visibility = view == Details ? Visibility.Visible : Visibility.Collapsed;
        Report.Visibility = view == Report ? Visibility.Visible : Visibility.Collapsed;
    }

    async Task NameAugments(Result result)
    {
        try
        {
            var names = await Meta.AugmentNames(result.Game.QueueId, closing.Token);
            if (names.Count > 0 && ReferenceEquals(Details.DataContext, result)) Details.DataContext = result.NamedAugments(names);
        }
        catch (Exception ex) when (AdviceView.Unavailable(ex)) { }
    }

    LeagueClient? local;
    bool external;
    int version;

    public void Connect(LeagueClient? client)
    {
        if (client == local) return;
        local = client;
        version++;
        if (external) return;
        Report.DataContext = null;
        Show(null);
        if (IsVisible) LoadMine();
    }

    public void PrepareLookup(string riotId)
    {
        version++;
        external = true;
        HidePublic();
        Show(null);
        Report.DataContext = null;
        Feedback.Text = "";
        PlayerId.Text = riotId;
        PlayerId.Focus();
    }

    void MyLeague(object sender, RoutedEventArgs e)
    {
        external = false;
        LoadMine();
    }

    public static string LpFolder => Path.GetDirectoryName(RiotSettings.KeyFile)!;

    async void LoadMine()
    {
        int request = ++version;
        HidePublic();
        KeyPanel.Visibility = Visibility.Collapsed;
        Secret.Clear();
        Show(null);
        if (local == null) { Feedback.Text = "Open League Client to load your profile."; return; }
        Feedback.Text = "Reading your League account…";
        try
        {
            var profile = await LocalProfile.Load(local, closing.Token, LpFolder);
            if (request != version || closing.IsCancellationRequested) return;
            Report.DataContext = profile;
            Report.ScrollToTop();
            Show(Report);
            Feedback.Text = profile.Warning ?? "Signed in through League Client · no API key needed";
        }
        catch (Exception ex) when (History.Missing(ex))
        {
            if (request == version) Feedback.Text = "Could not read your account. Sign in to League, then select My League.";
        }
    }

    public void Stop()
    {
        closing.Cancel();
        http.Dispose();
    }

    string? ReadKey()
    {
        try { return RiotSettings.ReadKey(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Feedback.Text = "Cannot read the local .env file. Check folder permissions.";
            return null;
        }
    }

    void ToggleKey(object sender, RoutedEventArgs e)
    {
        KeyPanel.Visibility = KeyPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        Secret.Clear();
    }

    void Save(object sender, RoutedEventArgs e)
    {
        try
        {
            RiotSettings.SaveKey(Secret.Password.Trim());
            Secret.Clear();
            KeyPanel.Visibility = Visibility.Collapsed;
            Feedback.Text = "Key saved locally. Click Test key or search for a player.";
        }
        catch (ArgumentException ex) { Feedback.Text = ex.Message; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Feedback.Text = "Could not save the key. Check folder permissions.";
        }
    }

    void OnEnter(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && SearchButton.IsEnabled) Search(sender, e);
    }

    void HidePublic()
    {
        PublicSearch.Visibility = PublicReport.Visibility = Visibility.Collapsed;
        PublicReport.DataContext = null;
    }

    void OfferPublic()
    {
        PublicSearch.Visibility = Visibility.Visible;
        Feedback.Text += " Search OP.GG sends the entered Riot ID and server to OP.GG.";
    }

    async void SearchPublic(object sender, RoutedEventArgs e)
    {
        if (!SearchBar.IsEnabled || PublicSearch.Visibility != Visibility.Visible) return;
        await LookupPublicAsync();
    }

    // Public OP.GG snapshot: works without a Riot API key.
    async Task LookupPublicAsync()
    {
        PrepareLookup(PlayerId.Text);
        KeyPanel.Visibility = Visibility.Collapsed;
        Secret.Clear();
        SearchBar.IsEnabled = false;
        Feedback.Text = "Loading the public OP.GG profile…";
        try
        {
            var result = await Meta.LookupPublic(PlayerId.Text, (string)Platform.SelectedItem, closing.Token);
            PublicReport.DataContext = result;
            PublicReport.ScrollToTop();
            Show(PublicReport);
            Feedback.Text = "OP.GG · Public snapshot, not live. Match details and LP changes unavailable." +
                (result.Champions.Length == 0 ? " No champion statistics available." : "");
        }
        catch (ArgumentException ex) { Feedback.Text = ex.Message; }
        catch (Exception ex) when (AdviceView.Unavailable(ex))
        {
            Feedback.Text = "Could not verify this OP.GG profile. Check the Riot ID and server or try again later.";
            OfferPublic();
        }
        finally { SearchBar.IsEnabled = true; }
    }

    async void Search(object sender, RoutedEventArgs e)
    {
        bool checkOnly = sender == Verify;
        if (!checkOnly) PrepareLookup(PlayerId.Text);
        Feedback.Text = "";
        var key = ReadKey();
        if (string.IsNullOrWhiteSpace(key) && !checkOnly)
        {
            // Without a Riot API key the public OP.GG snapshot is the only source: search it directly.
            KeyPanel.Visibility = Visibility.Visible;
            Feedback.Text = "No Riot API key saved.";
            OfferPublic();
            await LookupPublicAsync();
            return;
        }
        await SearchRiot(key, checkOnly);
    }

    public async Task SearchRiot(string? key, bool checkOnly)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            KeyPanel.Visibility = Visibility.Visible;
            if (Feedback.Text.Length == 0) Feedback.Text = "No Riot API key saved.";
            if (!checkOnly) OfferPublic();
            return;
        }
        SearchBar.IsEnabled = false;
        KeyPanel.Visibility = Visibility.Collapsed;
        Secret.Clear();
        Feedback.Text = checkOnly ? "Checking Riot platform access…" : "Loading profile and recent matches…";
        try
        {
            if (checkOnly)
            {
                await api.CheckAccess((string)Platform.SelectedItem, key, closing.Token);
                Feedback.Text = $"Connected to Riot status API · {Platform.SelectedItem}. Player access is checked on search.";
                return;
            }
            var result = await api.Lookup(PlayerId.Text, (string)Platform.SelectedItem, key, closing.Token);
            Report.DataContext = result;
            Report.ScrollToTop();
            Show(Report);
            Feedback.Text = result.Warning ?? (result.Games.Count == 0 ? "Riot API · No games returned for this region." :
                $"Riot API · Latest match returned: {result.Games[0].Date}");
            if (result.Warning != null || result.Games.Count == 0) OfferPublic();
        }
        catch (ArgumentException ex) { Feedback.Text = ex.Message; }
        catch (OperationCanceledException) { Feedback.Text = "Request timed out. Try again."; }
        catch (JsonException) { Feedback.Text = "Riot returned incomplete data. Try again later."; }
        catch (HttpRequestException ex)
        {
            Feedback.Text = ex.StatusCode switch
            {
                HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => "Riot denied access. Check the key, its expiry and app permissions.",
                HttpStatusCode.NotFound => "Player not found. Check the Riot ID, tag and League server.",
                HttpStatusCode.TooManyRequests => ex.Message,
                null => "Unable to reach Riot. Check your connection.",
                _ => $"Riot returned HTTP {(int)ex.StatusCode}. Try again later."
            };
            if (ex.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                KeyPanel.Visibility = Visibility.Visible;
        }
        finally
        {
            SearchBar.IsEnabled = true;
            if (!checkOnly && Report.DataContext == null && !closing.IsCancellationRequested) OfferPublic();
        }
    }
}
