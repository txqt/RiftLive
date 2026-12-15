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
        Source.Text = $"OP.GG · {team.Builds.Length}/{team.Checked} recent Pro lineups verified · {team.Pairs.Length} Master+ pairs" +
            (count == 0 ? "\nNo verified Pro build for these allies." : $"\nMatching Pro builds: {count} · At least one shared ally · Not a win prediction");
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
        Sort.ItemsSource = new[] { "Recommended", "Win rate", "Common", "Pro builds · Ranked", "Tournament builds", "One-trick builds", "Master+ · Ranked", "Playstyle builds", "Builds with allies" };
        Ally.SelectionChanged += (_, _) => ShowTeam();
        Styles.SelectionChanged += (_, _) =>
        {
            if (Sort.SelectedIndex != Playstyle || Styles.SelectedItem is not Meta.Playstyle style) return;
            Cards.ItemsSource = style.Rows;
            Source.Text = $"Blitz.gg · {style.Patch} · Adjusted win rate · Most common choices within this style";
        };
        OtpRegion.ItemsSource = RiotApi.Regions.Keys;
        OtpRegion.SelectedItem = RiotSettings.DetectPlatform() ?? "VN2";
        OtpRegion.SelectionChanged += (_, _) => { if (Sort.SelectedIndex == Otp) LoadSelection(); };
        Sort.SelectedIndex = 0;
        Position.ItemsSource = new[] { "All roles", "top", "jungle", "mid", "adc", "support" };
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
            (Position.SelectedIndex <= 0 || p.Position == (string)Position.SelectedItem) &&
            (Wins.IsChecked != true || p.Stats.StartsWith("WIN")) &&
            (Latest.IsChecked != true || p.Patch == current.Patch) &&
            (p.Kind.Contains(query, StringComparison.OrdinalIgnoreCase) || p.Stats.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        Cards.ItemsSource = rows;
        var source = Sort.SelectedIndex switch
        {
            Tournament => "Games of Legends · Tournaments",
            Otp => "Blitz.gg OTP list × OP.GG ranked matches",
            _ => "OP.GG Esports · Ranked · Local time"
        };
        Source.Text = $"{source} · {rows.Length}/{pros.Length} games · Final items";
        if (rows.Length == 0) Source.Text += " · No matching samples";
    }

    public static bool Unavailable(Exception ex) => ex is HttpRequestException or OperationCanceledException or FormatException or RegexMatchTimeoutException or System.Text.Json.JsonException;

    public async Task<Advice?> Load(int id, string? mode, string lane, CancellationToken token, int queue = 0)
    {
        Clear();
        if (mode == null || !Loadout.Champions.TryGetValue(id, out var entry)) return null;
        Header.Text = entry.Name + "  /  " + Meta.Label(mode);
        Source.Text = "Loading recommendations…";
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
            if (request == pending) Source.Text = "No build available from the public source. Try again later.";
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
        Header.Text = Loadout.Champions[data.Id].Name + "  /  Builds";
        Sort.Visibility = Visibility.Visible;
        UpdateRows();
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
        Source.Text = data.Source + (data.Rows.Any(r => r.Win != null) ? "  ·  Pick % / games / win %" : "  ·  No rates published");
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
            Source.Text = "Choose a Ranked champion with a known role.";
            return;
        }
        Source.Text = "Loading public builds…";
        ProSearch.Clear();
        Wins.IsChecked = Latest.IsChecked = false;
        var token = request?.Token ?? default;
        try
        {
            if (selection == Team)
            {
                if (data.Mode != "ranked" || data.Queue is not (0 or 420) || data.Lane == "" || data.Patch == "")
                {
                    Source.Text = "Select a Ranked Solo/Duo champion with a known role and patch.";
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
                    Source.Text = "No playstyles verified for this queue, role and patch.";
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
            var opponents = new Dictionary<int, string> { [0] = "All matchups" };
            foreach (var id in pros.Select(p => p.Opponent).Distinct().Where(Loadout.Champions.ContainsKey).OrderBy(id => Loadout.Champions[id].Name))
                opponents[id] = "vs " + Loadout.Champions[id].Name;
            Opponent.ItemsSource = opponents.Select(p =>
                new { p.Key, Option = p.Value, Portrait = Loadout.Champions.GetValueOrDefault(p.Key)?.Portrait }).ToArray();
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
            if (sequence == requestId && current == data) Source.Text = "Builds unavailable from this source.";
        }
    }
}
