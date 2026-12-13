using System.Windows;
using System.Windows.Controls;

namespace RiftLive;

public partial class MetaPane : UserControl
{
    Standing[] entries = [];
    readonly string[] modes = ["ranked", "aram", "aram-mayhem", "classic", "arena", "urf", "aram-mayhem-classic"];
    string SelectedMode => modes[Mode.SelectedIndex];
    CancellationTokenSource? query;

    public MetaPane()
    {
        InitializeComponent();
        Mode.ItemsSource = modes.Select(Meta.Label);
        Role.ItemsSource = new[] { "All roles", "top", "jungle", "mid", "adc", "support" };
        Topic.ItemsSource = new[] { "Champion builds", "Counters", "Synergies", "One tricks", "VN ladder", "Live pro games" };
        LiveRegion.ItemsSource = Meta.SpectateRegions;
        LiveRegion.SelectedIndex = 0;
        LiveRegion.SelectionChanged += (_, _) => DetailsChanged();
        Mode.SelectedIndex = Role.SelectedIndex = Topic.SelectedIndex = 0;
        Mode.SelectionChanged += (_, _) => Load();
        Role.SelectionChanged += (_, _) => Filter();
        Ranking.ItemsSource = new[] { "Tier list", "Win rate", "Pick rate", "Name" };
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
        Status.Text = "Loading OP.GG rankings…";
        try
        {
            var rows = await Meta.Tiers(mode, default);
            if (mode != SelectedMode || !IsVisible) return;
            entries = rows;
            Status.Text = (rows[0].Grade.StartsWith("T") ? "OP.GG" : "Blitz.gg") + "  ·  Search by champion name";
            Filter();
        }
        catch (Exception ex) when (AdviceView.Unavailable(ex))
        {
            if (mode == SelectedMode) Status.Text = "Rankings unavailable. Reopen Meta to retry.";
        }
    }

    void Filter()
    {
        var rows = entries.Where(x => (!Role.IsEnabled || Role.SelectedIndex == 0 || x.Lane == (string)Role.SelectedItem) &&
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

    bool LiveSelected => Topic.SelectedItem as string == "Live pro games";
    void RefreshLive(object sender, RoutedEventArgs e) => DetailsChanged();
    void OpenSpectate(object sender, RoutedEventArgs e)
    {
        if (!LiveSelected || LiveRegion.SelectedItem is not string region) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Meta.SpectateUrl(region)) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { Details.Text = "Could not open the browser."; }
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
            Details.Text = "Looking for live games…";
            try
            {
                var games = await Meta.LivePros(region, pending.Token);
                if (pending != query) return;
                Details.Text = $"OP.GG · {region} · {games.Length} live at {DateTime.Now:HH:mm:ss} · Times at refresh\n" +
                    "Open OP.GG and select Spectate for the player. League Client is required.\n\n" +
                    (games.Length == 0 ? "No games available to spectate." : string.Join("\n\n", games));
            }
            catch (Exception ex) when (AdviceView.Unavailable(ex))
            {
                if (pending == query) Details.Text = "Live games unavailable. Refresh or open OP.GG.";
            }
            return;
        }
        if (List.SelectedItem is not Standing row) return;
        if (Topic.SelectedIndex == 0)
        {
            await Advice.Load(row.Id, SelectedMode, row.Lane, pending.Token);
            return;
        }
        var title = (string)Topic.SelectedItem;
        if (Topic.SelectedIndex is 1 or 2 or 3 && SelectedMode != "ranked")
        {
            Details.Text = "Choose Ranked to see lane matchups and synergies.";
            return;
        }
        Details.Text = "Loading public statistics…";
        try
        {
            var lines = title == "VN ladder" ? await Meta.Ladder(pending.Token) :
                await Meta.ChampionStats(title, row.Id, row.Lane, pending.Token);
            if (pending != query) return;
            Details.Text = (title == "VN ladder" ? "OP.GG   /   Vietnam leaderboard" : "Blitz.gg   /   " + row.Champion.Name + " · " + row.Lane + " · " + title)
                + "\n\n" +
                (lines.Length == 0 ? "No published samples." : string.Join("\n", lines));
        }
        catch (Exception ex) when (AdviceView.Unavailable(ex))
        {
            if (pending == query) Details.Text = "Data unavailable from the selected source.";
        }
    }

    void PatchNotes(object sender, RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://www.leagueoflegends.com/en-us/news/tags/patch-notes/") { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { Details.Text = "Could not open the browser."; }
    }
}
