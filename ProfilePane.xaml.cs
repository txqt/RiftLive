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
    string regionKey = "Profile.Server";

    public ProfilePane()
    {
        InitializeComponent();
        // Re-applies code-set text when the language changes.
        Lang.Changed += () =>
        {
            RegionLabel.Text = Lang.T(regionKey);
            FileHint.Text = Lang.T("Profile.KeyStored", RiotSettings.KeyFile);
            if (feedback != null) Feedback.Text = feedback();
            // Rebinding re-evaluates the computed labels (rank record, queue names) in the new language.
            if (Report.DataContext is Profile profile) Report.DataContext = profile with { Games = profile.Games.Select(g => g with { }).ToList() };
            if (PublicReport.DataContext is Meta.PublicProfile publicProfile) PublicReport.DataContext = publicProfile with { };
        };
        api = new RiotApi(http);
        var detected = RiotSettings.DetectPlatform();
        Platform.ItemsSource = RiotApi.Regions.Keys;
        Platform.SelectedItem = detected ?? "VN2";
        regionKey = detected == null ? "Profile.Server" : "Profile.ServerAuto";
        RegionLabel.Text = Lang.T(regionKey);
        Platform.SelectionChanged += (_, _) => { regionKey = "Profile.Server"; RegionLabel.Text = Lang.T(regionKey); };
        FileHint.Text = Lang.T("Profile.KeyStored", RiotSettings.KeyFile);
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
        feedback = null;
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
        if (local == null) { Say("Profile.OpenClient"); return; }
        Say("Profile.ReadingAccount");
        try
        {
            var profile = await LocalProfile.Load(local, closing.Token, LpFolder);
            if (request != version || closing.IsCancellationRequested) return;
            Report.DataContext = profile;
            Report.ScrollToTop();
            Show(Report);
            Say(() => profile.Warning ?? Lang.T("Profile.SignedIn"));
        }
        catch (Exception ex) when (History.Missing(ex))
        {
            if (request == version) Say("Profile.CannotReadAccount");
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
            Say("Profile.EnvUnreadable");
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
            Say("Profile.KeySaved");
        }
        catch (ArgumentException ex) { var message = ex.Message; Say(() => message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Say("Profile.KeySaveFailed");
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
        var previous = feedback?.Invoke() ?? Feedback.Text;
        Say(() => previous + Lang.T("Profile.OfferPublic"));
    }

    Func<string>? feedback;
    void Say(Func<string> text)
    {
        feedback = text;
        Feedback.Text = text();
    }
    void Say(string key, params object[] args) => Say(() => Lang.T(key, args));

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
        Say("Profile.LoadingPublic");
        try
        {
            var result = await Meta.LookupPublic(PlayerId.Text, (string)Platform.SelectedItem, closing.Token);
            PublicReport.DataContext = result;
            PublicReport.ScrollToTop();
            Show(PublicReport);
            Say(() => Lang.T("Profile.PublicSnapshot") +
                (result.Champions.Length == 0 ? Lang.T("Profile.NoChampionStats") : ""));
        }
        catch (ArgumentException ex) { var message = ex.Message; Say(() => message); }
        catch (Exception ex) when (AdviceView.Unavailable(ex))
        {
            Say("Profile.PublicUnverified");
            OfferPublic();
        }
        finally { SearchBar.IsEnabled = true; }
    }

    async void Search(object sender, RoutedEventArgs e)
    {
        bool checkOnly = sender == Verify;
        if (!checkOnly) PrepareLookup(PlayerId.Text);
        feedback = null;
        Feedback.Text = "";
        var key = ReadKey();
        if (string.IsNullOrWhiteSpace(key) && !checkOnly)
        {
            // Without a Riot API key the public OP.GG snapshot is the only source: search it directly.
            KeyPanel.Visibility = Visibility.Visible;
            Say("Profile.NoKey");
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
            if (Feedback.Text.Length == 0) Say("Profile.NoKey");
            if (!checkOnly) OfferPublic();
            return;
        }
        SearchBar.IsEnabled = false;
        KeyPanel.Visibility = Visibility.Collapsed;
        Secret.Clear();
        Say(() => checkOnly ? Lang.T("Profile.CheckingAccess") : Lang.T("Profile.LoadingProfile"));
        try
        {
            if (checkOnly)
            {
                await api.CheckAccess((string)Platform.SelectedItem, key, closing.Token);
                Say(() => Lang.T("Profile.Connected", Platform.SelectedItem));
                return;
            }
            var result = await api.Lookup(PlayerId.Text, (string)Platform.SelectedItem, key, closing.Token);
            Report.DataContext = result;
            Report.ScrollToTop();
            Show(Report);
            Say(() => result.Warning ?? (result.Games.Count == 0 ? Lang.T("Profile.NoGames") :
                Lang.T("Profile.LatestMatch", result.Games[0].Date)));
            if (result.Warning != null || result.Games.Count == 0) OfferPublic();
        }
        catch (ArgumentException ex) { var message = ex.Message; Say(() => message); }
        catch (OperationCanceledException) { Say("Profile.Timeout"); }
        catch (JsonException) { Say("Profile.Incomplete"); }
        catch (HttpRequestException ex)
        {
            var status = ex.StatusCode;
            var message = ex.Message;
            Say(() => status switch
            {
                HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => Lang.T("Profile.Forbidden"),
                HttpStatusCode.NotFound => Lang.T("Profile.NotFound"),
                HttpStatusCode.TooManyRequests => Lang.T("Profile.RateLimited"),
                null => Lang.T("Profile.Unreachable"),
                _ => Lang.T("Profile.HttpError", (int)status!)
            });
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
