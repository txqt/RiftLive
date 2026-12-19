using System.Net.Http;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace RiftLive;

public partial class AdviceView : UserControl
{
    Advice? current;
    Advice? masters;
    const int Ranked = 3, Tournament = 4, Otp = 5, MasterPlus = 6, Playstyle = 7, Team = 8;
    bool Individual => Sort.SelectedIndex is Ranked or Tournament or Otp or Team;
    Meta.TeamSamples? team;
    int[] allies = [];

    public void SetAllies(int[] ids)
    {
        if (allies.SequenceEqual(ids)) return;
        allies = ids;
        ShowTeam();
    }

    void ShowTeam()
    {
        if (team == null || Sort.SelectedIndex != Team) return;
        var ids = Tag as string == "Draft" ? allies : Ally.SelectedValue is int id ? [id] : Array.Empty<int>();
        var rows = team.For(ids);
        Cards.ItemsSource = rows;
        var count = rows.Count(p => p.Items.Length > 0);
        Source.Text = Lang.T("Advice.ProTeamSource", team.Builds.Length, team.Checked, team.Pairs.Length) +
            (count == 0 ? "\n" + Lang.T("Advice.NoProForAllies") : "\n" + Lang.T("Advice.MatchingPro", count));
    }
    Recommendation[] pros = [];
    int requestId;
    public event Action<Advice, Recommendation, bool>? Use;
    void SelectRow(object sender, RoutedEventArgs e)
    {
        if ((Sort.SelectedIndex == MasterPlus ? masters : current) is { } data && sender is Button { Tag: Recommendation row })
            Use?.Invoke(data, row, Individual);
    }
    CancellationTokenSource? request;
    public AdviceView()
    {
        InitializeComponent();
        // Re-renders the shown build when the language changes.
        Lang.Changed += () => { FillSort(); FillPosition(); FillOpponents(); if (current != null) Show(current); };
        FillSort();
        Ally.SelectionChanged += (_, _) => ShowTeam();
        Styles.SelectionChanged += (_, _) =>
        {
            if (Sort.SelectedIndex != Playstyle || Styles.SelectedItem is not Meta.Playstyle style) return;
            Cards.ItemsSource = style.Rows;
            Source.Text = Lang.T("Advice.PlaystyleSource", style.Patch);
        };
        OtpRegion.ItemsSource = RiotApi.Regions.Keys;
        OtpRegion.SelectedItem = RiotSettings.DetectPlatform() ?? "VN2";
        OtpRegion.SelectionChanged += (_, _) => { if (Sort.SelectedIndex == Otp) LoadSelection(); };
        Sort.SelectedIndex = 0;
        Position.SelectedValuePath = "Tag";
        FillPosition();
        Position.SelectedIndex = 0;
        Opponent.SelectionChanged += (_, _) => Filter();
        Position.SelectionChanged += (_, _) => Filter();
        ProSearch.TextChanged += (_, _) => Filter();
        Wins.Click += (_, _) => Filter();
        Latest.Click += (_, _) => Filter();
    }

    void Filter()
    {
        if (current == null || !Individual || ProFilters.Visibility != Visibility.Visible) return;
        var vs = Opponent.SelectedValue is int id ? id : 0;
        var query = ProSearch.Text.Trim();
        var rows = pros.Where(p => (vs == 0 || p.Opponent == vs) &&
            (Position.SelectedIndex <= 0 || p.Position == Position.SelectedValue as string) &&
            (Wins.IsChecked != true || p.Stats.StartsWith("WIN")) &&
            (Latest.IsChecked != true || p.Patch == current.Patch) &&
            (p.Kind.Contains(query, StringComparison.OrdinalIgnoreCase) || p.Stats.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        Cards.ItemsSource = rows;
        var source = Sort.SelectedIndex switch
        {
            Tournament => Lang.T("Advice.GolSource"),
            Otp => Lang.T("Advice.OtpSource"),
            _ => Lang.T("Advice.ProSource")
        };
        Source.Text = Lang.T("Advice.GamesCount", source, rows.Length, pros.Length);
        if (rows.Length == 0) Source.Text += Lang.T("Advice.NoMatchingSamples");
    }

    public static bool Unavailable(Exception ex) => ex is HttpRequestException or OperationCanceledException or FormatException or RegexMatchTimeoutException or System.Text.Json.JsonException;

    public async Task<Advice?> Load(int id, string? mode, string lane, CancellationToken token, int queue = 0)
    {
        Clear();
        if (mode == null || !Loadout.Champions.TryGetValue(id, out var entry)) return null;
        Header.Text = entry.Name + "  /  " + Meta.Label(mode);
        Source.Text = Lang.T("Advice.LoadingRecs");
        var pending = request = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            var data = await Meta.Get(id, mode, lane, pending.Token);
            if (pending != request || pending.IsCancellationRequested) return null;
            data = data with { Queue = queue };
            if (queue == 1750) data = data with { Rows = data.Rows.Where(r => r.Kind != "Duos").ToArray() };
            Show(data);
            return data;
        }
        catch (Exception ex) when (Unavailable(ex))
        {
            if (request == pending) Source.Text = Lang.T("Advice.NoBuild");
            return null;
        }
    }

    public void Clear()
    {
        request?.Cancel();
        request?.Dispose();
        request = null;
        current = masters = null;
        team = null;
        Ally.Visibility = Visibility.Collapsed;
        Ally.ItemsSource = null;
        Styles.Visibility = Visibility.Collapsed;
        Styles.ItemsSource = null;
        OtpRegion.Visibility = Visibility.Collapsed;
        requestId++;
        pros = [];
        ProFilters.Visibility = Visibility.Collapsed;
        ProSearch.Clear();
        Wins.IsChecked = Latest.IsChecked = false;
        Sort.SelectedIndex = 0;
        Sort.Visibility = Visibility.Collapsed;
        Cards.ItemsSource = null;
        Runes.ItemsSource = null;
        Header.Text = Source.Text = "";
        AugmentChips.ItemsSource = null;
    }

    public void Show(Advice data)
    {
        current = data;
        Header.Text = Lang.T("Advice.Header", Loadout.Champions[data.Id].Name, Lang.T("Nav.Builds"));
        Sort.Visibility = Visibility.Visible;
        UpdateRows();
    }

    // Rebuilt on language change; the selection is kept by index or stable tag.
    void FillSort()
    {
        int index = Sort.SelectedIndex;
        Sort.ItemsSource = new[] { "Common.Recommended", "Advice.SortWinRate", "Advice.SortCommon", "Advice.SortPro", "Advice.SortTournament", "Advice.SortOtp", "Advice.SortMaster", "Advice.SortPlaystyle", "Advice.SortAllies" }.Select(key => Lang.Item(key)).ToArray();
        Sort.SelectedIndex = index >= 0 ? index : 0;
    }

    int[] opponents = [];
    // Rebuilt on language change; the chosen opponent is kept by id.
    void FillOpponents()
    {
        if (opponents.Length == 0) return;
        var selected = Opponent.SelectedValue as int?;
        var options = new Dictionary<int, string> { [0] = Lang.T("Advice.AllMatchups") };
        foreach (var id in opponents) options[id] = Lang.T("Advice.Versus", Loadout.Champions[id].Name);
        Opponent.ItemsSource = options.Select(p =>
            new { p.Key, Option = p.Value, Portrait = Loadout.Champions.GetValueOrDefault(p.Key)?.Portrait }).ToArray();
        Opponent.SelectedValue = selected ?? 0;
    }

    void FillPosition()
    {
        var selected = Position.SelectedValue;
        Position.ItemsSource = new[] { ("", "Meta.AllRoles"), ("top", "Play.Top"), ("jungle", "Play.Jungle"), ("mid", "Play.Mid"), ("adc", "Play.Bot"), ("support", "Play.Support") }
            .Select(x => Lang.Item(x.Item2, x.Item1)).ToArray();
        if (selected != null) Position.SelectedValue = selected;
    }

    void UpdateRows()
    {
        var data = Sort.SelectedIndex == MasterPlus ? masters : current;
        if (data == null) return;
        var rows = data.Rows.AsEnumerable();
        if (Sort.SelectedIndex == 0) rows = rows.DistinctBy(r => r.Kind);
        if (Sort.SelectedIndex is 1 or 2)
            rows = rows.GroupBy(r => r.Kind).SelectMany(g => g.OrderByDescending(r => Sort.SelectedIndex == 1 ? r.Win : r.Pick));
        Cards.ItemsSource = rows.ToArray();
        Source.Text = data.Source + (data.Rows.Any(r => r.Win != null) ? Lang.T("Advice.RatesSuffix") : Lang.T("Advice.NoRates"));
        Runes.ItemsSource = data.Perks.Length == 9 ? Loadout.Icons(data.Perks.Take(6).Select(id => $"r{id}")) : null;
        var named = Augment.Named(data.Augments);
        Icons.Preload(named.SelectMany(a => new[] { a.IconUrl, a.LargeIconUrl }));
        AugmentChips.ItemsSource = named;
    }

    void SortChanged(object sender, SelectionChangedEventArgs e) => LoadSelection();

    async void LoadSelection()
    {
        if (current is not { } data) return;
        int sequence = ++requestId;
        ProFilters.Visibility = Visibility.Collapsed;
        var selection = Sort.SelectedIndex;
        team = null;
        Ally.Visibility = Visibility.Collapsed;
        Ally.ItemsSource = null;
        Styles.Visibility = Visibility.Collapsed;
        Styles.ItemsSource = null;
        OtpRegion.Visibility = selection == Otp ? Visibility.Visible : Visibility.Collapsed;
        if (selection < Ranked) { UpdateRows(); return; }
        Cards.ItemsSource = null;
        Runes.ItemsSource = null;
        AugmentChips.ItemsSource = null;
        if (selection is Otp or MasterPlus && (data.Mode != "ranked" || data.Lane == ""))
        {
            Source.Text = Lang.T("Advice.ChooseRankedChampion");
            return;
        }
        Source.Text = Lang.T("Advice.LoadingPublicBuilds");
        ProSearch.Clear();
        Wins.IsChecked = Latest.IsChecked = false;
        var token = request?.Token ?? default;
        try
        {
            if (selection == Team)
            {
                if (data.Mode != "ranked" || data.Queue is not (0 or 420) || data.Lane == "" || data.Patch == "")
                {
                    Source.Text = Lang.T("Advice.SelectRankedChampion");
                    return;
                }
                var samples = await Meta.TeamGuides(data, token);
                if (sequence != requestId || current != data) return;
                team = samples;
                if (Tag as string != "Draft")
                {
                    var ids = samples.Builds.SelectMany(b => b.Allies).Concat(samples.Pairs.Select(p => p.Champion)).Distinct();
                    Ally.ItemsSource = ids.Where(Loadout.Champions.ContainsKey).Select(i => new { Id = i, Loadout.Champions[i].Name }).ToArray();
                    if (Ally.HasItems) { Ally.SelectedIndex = 0; Ally.Visibility = Visibility.Visible; }
                }
                ShowTeam();
                return;
            }
            if (selection == Playstyle)
            {
                var styles = await Meta.Styles(data, token);
                if (sequence != requestId || current != data) return;
                if (styles.Length == 0)
                {
                    Source.Text = Lang.T("Advice.NoPlaystyles");
                    return;
                }
                Styles.ItemsSource = styles;
                Styles.Visibility = Visibility.Visible;
                Styles.SelectedIndex = 0;
                return;
            }
            if (selection == MasterPlus)
            {
                var guide = await Meta.Masters(data.Id, data.Lane, token);
                if (sequence != requestId || current != data) return;
                masters = guide;
                UpdateRows();
                return;
            }
            var pro = selection switch
            {
                Tournament => await Meta.Tournaments(data.Id, token),
                Otp => await Meta.OneTricks(data.Id, data.Lane, (string)OtpRegion.SelectedItem, token),
                _ => await Meta.Pro(data.Id, token)
            };
            if (sequence != requestId || current != data) return;
            pros = pro;
            opponents = pros.Select(p => p.Opponent).Distinct().Where(Loadout.Champions.ContainsKey)
                .OrderBy(id => Loadout.Champions[id].Name).ToArray();
            FillOpponents();
            Opponent.SelectedIndex = 0;
            Position.SelectedIndex = 0;
            Position.IsEnabled = selection == Ranked;
            Latest.IsEnabled = selection == Ranked && data.Mode == "ranked" && data.Patch != "";
            if (!Latest.IsEnabled) Latest.IsChecked = false;
            ProFilters.Visibility = Visibility.Visible;
            Filter();
        }
        catch (Exception ex) when (Unavailable(ex))
        {
            if (sequence == requestId && current == data) Source.Text = Lang.T("Advice.BuildsUnavailable");
        }
    }
}
