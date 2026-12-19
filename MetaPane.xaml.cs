using System.Windows;
using System.Windows.Controls;

namespace RiftLive;

public partial class MetaPane : UserControl
{
    Standing[] entries = [];
    readonly string[] modes = ["ranked", "aram", "aram-mayhem", "classic", "arena", "urf", "aram-mayhem-classic"];
    string SelectedMode => Mode.SelectedIndex >= 0 ? modes[Mode.SelectedIndex] : modes[0];
    CancellationTokenSource? query;

    public MetaPane()
    {
        InitializeComponent();
        Lang.Changed += () => { FillChoices(); Filter(); DetailsChanged(); };
        Role.SelectedValuePath = "Tag";
        Topic.SelectedValuePath = "Tag";
        FillChoices();
        LiveRegion.ItemsSource = Meta.SpectateRegions;
        LiveRegion.SelectedIndex = 0;
        LiveRegion.SelectionChanged += (_, _) => DetailsChanged();
        Mode.SelectedIndex = Role.SelectedIndex = Topic.SelectedIndex = 0;
        Mode.SelectionChanged += (_, _) => Load();
        Role.SelectionChanged += (_, _) => Filter();
        Ranking.SelectedIndex = 0;
        Ranking.SelectionChanged += (_, _) => Filter();
        Search.TextChanged += (_, _) => Filter();
        List.SelectionChanged += (_, _) => { if (!LiveSelected) DetailsChanged(); };
        Topic.SelectionChanged += (_, _) => DetailsChanged();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) { ClearDetails(); return; }
            Load();
            if (LiveSelected) DetailsChanged();
        };
    }

    async void Load()
    {
        string mode = SelectedMode;
        Role.IsEnabled = mode is "ranked" or "classic";
        entries = [];
        Filter();
        Status.Text = Lang.T("Meta.LoadingRankings");
        try
        {
            var rows = await Meta.Tiers(mode, default);
            if (!IsVisible || mode != SelectedMode) return;
            entries = rows;
            Status.Text = Lang.T("Meta.SearchByName", rows[0].Grade.StartsWith("T") ? "OP.GG" : "Blitz.gg");
            Filter();
        }
        catch (Exception ex) when (AdviceView.Unavailable(ex))
        {
            if (IsVisible && mode == SelectedMode) Status.Text = Lang.T("Meta.RankingsUnavailable");
        }
    }

    // Rebuilt on language change; selections are kept by index or stable tag.
    void FillChoices()
    {
        int mode = Mode.SelectedIndex, ranking = Ranking.SelectedIndex;
        var role = Role.SelectedValue;
        var topic = Topic.SelectedValue;
        Mode.ItemsSource = modes.Select(m => Lang.T("Mode." + m.Replace("-", "") switch
        {
            "aram" => "Aram", "arammayhem" => "AramMayhem", "arena" => "Arena", "classic" => "Classic",
            "urf" => "Urf", "arammayhemclassic" => "MayhemClassic", _ => "Ranked"
        })).ToArray();
        Role.ItemsSource = new[] { ("", "Meta.AllRoles"), ("top", "Play.Top"), ("jungle", "Play.Jungle"), ("mid", "Play.Mid"), ("adc", "Play.Bot"), ("support", "Play.Support") }
            .Select(x => Lang.Item(x.Item2, x.Item1)).ToArray();
        Topic.ItemsSource = new[] { ("Champion builds", "Meta.TopicBuilds"), ("Counters", "Meta.TopicCounters"), ("Synergies", "Meta.TopicSynergies"), ("One tricks", "Meta.TopicOtp"), ("VN ladder", "Meta.TopicLadder"), ("Live pro games", "Meta.TopicLive") }
            .Select(x => Lang.Item(x.Item2, x.Item1)).ToArray();
        Ranking.ItemsSource = new[] { "Meta.TierList", "Meta.WinRate", "Meta.PickRate", "Meta.Name" }.Select(key => Lang.Item(key)).ToArray();
        Mode.SelectedIndex = mode;
        if (role != null) Role.SelectedValue = role;
        if (topic != null) Topic.SelectedValue = topic;
        Ranking.SelectedIndex = ranking;
    }

    void Filter()
    {
        var rows = entries.Where(x => (!Role.IsEnabled || Role.SelectedIndex == 0 || x.Lane == Role.SelectedValue as string) &&
            x.Champion.Name.Contains(Search.Text.Trim(), StringComparison.OrdinalIgnoreCase));
        List.ItemsSource = (Ranking.SelectedIndex switch
        {
            1 => rows.OrderByDescending(x => x.Win),
            2 => rows.OrderByDescending(x => x.Pick),
            3 => rows.OrderBy(x => x.Champion.Name),
            _ => rows
        }).ToArray();
        if (List.Items.Count > 0) List.SelectedIndex = 0;
    }

    void ClearDetails()
    {
        var previous = query;
        query = null;
        previous?.Cancel();
        previous?.Dispose();
        Advice.Clear();
        Details.Text = "";
    }

    bool LiveSelected => Topic.SelectedValue as string == "Live pro games";
    void RefreshLive(object sender, RoutedEventArgs e) => DetailsChanged();
    void OpenSpectate(object sender, RoutedEventArgs e)
    {
        if (!LiveSelected || LiveRegion.SelectedItem is not string region) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Meta.SpectateUrl(region)) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { Details.Text = Lang.T("Meta.OpenBrowserFailed"); }
    }

    async void DetailsChanged()
    {
        ClearDetails();
        Scroll.ScrollToTop();
        LiveOptions.Visibility = LiveSelected ? Visibility.Visible : Visibility.Collapsed;
        if (!IsVisible) return;
        var pending = query = new();
        if (LiveSelected)
        {
            var region = (string)LiveRegion.SelectedItem;
            Details.Text = Lang.T("Meta.LookingLive");
            try
            {
                var games = await Meta.LivePros(region, pending.Token);
                if (pending != query) return;
                Details.Text = Lang.T("Meta.LiveHeader", region, games.Length, DateTime.Now.ToString("HH:mm:ss")) + "\n" +
                    Lang.T("Meta.LiveHowTo") + "\n\n" +
                    (games.Length == 0 ? Lang.T("Meta.NoLiveGames") : string.Join("\n\n", games));
            }
            catch (Exception ex) when (AdviceView.Unavailable(ex))
            {
                if (pending == query) Details.Text = Lang.T("Meta.LiveUnavailable");
            }
            return;
        }
        if (List.SelectedItem is not Standing row) return;
        if (Topic.SelectedIndex == 0)
        {
            await Advice.Load(row.Id, SelectedMode, row.Lane, pending.Token);
            return;
        }
        var title = Topic.SelectedValue as string ?? "";
        var label = Topic.SelectedItem is ComboBoxItem { Content: string content } ? content : title;
        if (Topic.SelectedIndex is 1 or 2 or 3 && SelectedMode != "ranked")
        {
            Details.Text = Lang.T("Meta.ChooseRanked");
            return;
        }
        Details.Text = Lang.T("Meta.LoadingStats");
        try
        {
            var lines = title == "VN ladder" ? await Meta.Ladder(pending.Token) :
                await Meta.ChampionStats(title, row.Id, row.Lane, pending.Token);
            if (pending != query) return;
            Details.Text = (title == "VN ladder" ? Lang.T("Meta.LadderHeader") : "Blitz.gg   /   " + row.Champion.Name + " · " + Meta.LaneLabel(row.Lane) + " · " + label)
                + "\n\n" +
                (lines.Length == 0 ? Lang.T("Meta.NoSamples") : string.Join("\n", lines));
        }
        catch (Exception ex) when (AdviceView.Unavailable(ex))
        {
            if (pending == query) Details.Text = Lang.T("Meta.DataUnavailable");
        }
    }

    void PatchNotes(object sender, RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://www.leagueoflegends.com/en-us/news/tags/patch-notes/") { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { Details.Text = Lang.T("Meta.OpenBrowserFailed"); }
    }
}
