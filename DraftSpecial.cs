using System.Windows;
using System.Windows.Controls;

namespace RiftLive;

public partial class DraftPane
{
    record Option(Row Player, string Action, int Target, string Caption, bool Enabled = true, bool Direct = false)
    {
        public Visibility Visible => Action == "" ? Visibility.Collapsed : Visibility.Visible;
        public Visibility Decline => Action == "accept" ? Visibility.Visible : Visibility.Collapsed;
    }

    readonly Dictionary<int, Standing> tiers = [];
    (long Game, int Id)? adviceKey;
    readonly AutoImport imports = new();
    (long Game, string? Mode)? tierKey;
    bool preferOpgg;
    int tierRequest;
    Advice? suggestion;
    public int Flash { get; set; }
    public int Strategy { get; set; }
    ImportOptions Options => new(AutoItems.IsChecked == true, AutoRunes.IsChecked == true, AutoSpells.IsChecked == true, Flash, Strategy);

    static Visibility When(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    void SwitchSource(object sender, RoutedEventArgs e)
    {
        if (busy || session is not { Source: "aram-mayhem" } s) return;
        preferOpgg = !preferOpgg;
        MayhemSource.Content = preferOpgg ? "Prefer: OP.GG" : "Prefer: Blitz.gg";
        RefreshTiers(s);
        ShowOptions(s);
    }

    void RefreshTiers(DraftSession s)
    {
        tierKey = (s.GameId, s.Source);
        tierRequest++;
        tiers.Clear();
        TierSource.Text = "";
        if (s.Subset && s.Source != null && client != null) _ = GetTiers(s, tierRequest);
    }

    void ShowSpecial(DraftSession s)
    {
        MayhemSource.Visibility = When(s.Source == "aram-mayhem");
        if (tierKey != (s.GameId, s.Source)) RefreshTiers(s);
        if (s.Subset) PhaseLabel.Text = s.Mode + (s.Choosing ? "  /  Champion select" : "  /  Build");
        else if (Meta.BotRift(s.QueueId)) PhaseLabel.Text = s.Mode + "  /  " + PhaseLabel.Text;
        SearchPanel.Visibility = When(!s.Subset && !s.Locked);
        ChoicePanel.Visibility = When(s.Choosing);
        SavedPanel.Visibility = When(!s.Choosing);
        DraftAdvice.Visibility = When(!s.Choosing && (s.Subset || s.Locked));
        NormalTeams.Visibility = When(!s.Subset);
        ShowOptions(s);
        BenchSection.Visibility = When(s.BenchEnabled && Bench.HasItems);
        Damage.Text = History?.Estimate(s.MyTeam.Select(p => p.ChampionId), s.QueueId) ?? "";
        if (History != null && s.TheirTeam.Any(p => p.ChampionId > 0))
            Damage.Text += "\nOpponents · " + History.Estimate(s.TheirTeam.Select(p => p.ChampionId), s.QueueId);
        Advice.SetAllies(s.MyTeam.Where(p => p.CellId != s.LocalPlayerCellId && p.ChampionId > 0).Select(p => p.ChampionId).ToArray());
        var id = s.Me?.ChampionId ?? 0;
        if (s.Locked && adviceKey != (s.GameId, id))
        {
            suggestion = null;
            adviceKey = (s.GameId, id);
            if (client != null) _ = Recommend(s, id);
        }
        else if (!s.Locked && adviceKey != null) { suggestion = null; adviceKey = null; Advice.Clear(); }
    }

    async Task GetTiers(DraftSession s, int request)
    {
        try
        {
            if (s.Source == "aram-mayhem") TierSource.Text = "Loading tiers…";
            var rows = await Meta.Tiers(s.Source!, stop, preferOpgg);
            if (request == tierRequest) SetTiers(s, rows);
        }
        catch (Exception ex) when (AdviceView.Unavailable(ex))
        {
            if (request == tierRequest && session?.Source == "aram-mayhem") TierSource.Text = "Tiers unavailable";
        }
    }

    public void SetTiers(DraftSession s, Standing[] standings)
    {
        if (session?.GameId != s.GameId || stop.IsCancellationRequested) return;
        if (s.Source == "aram-mayhem" && standings.Length > 0)
            TierSource.Text = "Tiers: " + standings[0].Provider;
        foreach (var standing in standings) tiers[standing.Id] = standing;
        ShowOptions(session);
    }

    void ShowOptions(DraftSession s)
    {
        string Tier(int id) => tiers.TryGetValue(id, out var info) ? $"{info.Grade}  ·  #{info.Rank}" : "";
        Row Champion(int id) => new(id, Loadout.Champions.GetValueOrDefault(id)?.Name ?? $"Champion {id}",
            Tier(id), Loadout.Champions.GetValueOrDefault(id));
        Option Ally(DraftPlayer p)
        {
            var row = TeamRow(p, s.LocalPlayerCellId, true);
            if (s.Subset) row = row with { Hint = (p == s.Me ? "You  " : "") + Tier(p.ChampionId) };
            var (action, caption) = s.Contract(p.CellId)?.State switch
            {
                "AVAILABLE" => ("request", "Trade"), "RECEIVED" => ("accept", "Accept"),
                "SENT" => ("cancel", "Cancel"), _ => ("", "")
            };
            return new(row, action, p.CellId, caption);
        }
        void Update(ItemsControl control, IEnumerable<Option> rows)
        {
            var next = rows.ToArray();
            if (control.ItemsSource is not Option[] old || !old.SequenceEqual(next)) control.ItemsSource = next;
        }
        Update(Allies, s.MyTeam.Select(Ally));
        Update(Bench, (s.BenchChampions ?? []).Where(b => b.ChampionId > 0).Select(b =>
            new Option(Champion(b.ChampionId), s.OnBench(b.ChampionId) ? "bench" : "", b.ChampionId, "", Direct: true)));
        Update(Offers, s.Offers.Select(id => new Option(Champion(id), "pick", id, "", s.Turn?.Type == "pick")));
        OfferHint.Text = s.Offers.Length == 0 ? "Waiting for your choices from League. Pick in League if they don't appear." :
            "Confirm a card to lock in." + (tiers.Count > 0 && s.Source != "aram-mayhem" ? "   ·   Tiers by OP.GG" : "");
    }

    async void Special(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: Option target, IsEnabled: true } button || session is not { Active: true } shown || busy) return;
        var action = button.Content as string == "No" ? "decline" : target.Action;
        if (action == "") return;
        string prompt = action switch
        {
            "pick" => "Lock in", "request" => "Request a trade for", "accept" => "Accept trade for",
            "cancel" => "Cancel trade for", "decline" => "Decline trade for", _ => "Swap for"
        };
        if (!target.Direct && MessageBox.Show(Window.GetWindow(this), $"{prompt} {target.Player.Title}?", "Rift Live",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await Run(async api =>
        {
            if (action == "pick") await api.Choose(shown, target.Target, true, stop);
            else await api.Swap(shown, target.Target, action, stop);
            Feedback.Text = "Request sent. Waiting for League.";
        });
    }

    void SelectRecommendation(Advice data, Recommendation row, bool pro)
    {
        if (session is not { Locked: true, Active: true } draft || draft.Me?.ChampionId != data.Id || data.Mode != draft.Source || busy) return;
        if (!data.CanImport || pro && data.Mode != "ranked")
        {
            Feedback.Text = "View only. This build is not for the current queue.";
            return;
        }
        if (row.Spells.Length == 2 && !pro)
        {
            var pair = Options.Arrange(row.Spells);
            SpellA.SelectedValue = pair[0];
            SpellB.SelectedValue = pair[1];
            Feedback.Text = "Pair selected. Press Apply spells to confirm.";
            return;
        }
        var build = Loadout.Suggested(data.Id, row.Items, []) with { Name = $"{row.Kind} · {Loadout.Champions[data.Id].Name}" };
        if (build.Items.Length == 0) { Feedback.Text = "No purchasable items in this row."; return; }
        ShowBuilds(true);
        if (pro && row.Spells.Length == 2)
        {
            var pair = Options.Arrange(row.Spells);
            SpellA.SelectedValue = pair[0];
            SpellB.SelectedValue = pair[1];
        }
        Build.ItemsSource = Build.Items.Cast<PlayerBuild>().Prepend(build).ToArray();
        Build.SelectedIndex = 0;
        Feedback.Text = pro && row.Spells.Length == 2 ? "Items and spells selected. Confirm each separately." :
            "Purchasable items selected. Press Add item set to confirm.";
    }

    public void ShowSuggestion(Advice data)
    {
        if (session is not { Locked: true } draft || draft.Me?.ChampionId != data.Id || draft.Source != data.Mode) return;
        Advice.Show(data);
        if (!data.CanImport) return;
        suggestion = data;
        ShowBuilds(true);
    }

    async Task Recommend(DraftSession shown, int id)
    {
        var enabled = Options;
        if (shown.Source == null)
        {
            Advice.Clear();
            Advice.Source.Text = "No verified guide for this queue.";
            return;
        }
        var lane = Meta.Lane(shown.Me?.AssignedPosition);
        var data = await Advice.Load(id, shown.Source, lane, stop, shown.QueueId);
        if (data != null && adviceKey == (shown.GameId, id)) ShowSuggestion(data);
        if (Meta.BotRift(shown.QueueId)) return;
        if (data != null && !data.AutoEligible && enabled.Any)
        {
            Feedback.Text = "This mode is view-only for recommendations.";
            return;
        }
        if (data == null || !shown.Active || session?.Active != true || adviceKey != (shown.GameId, id) ||
            !enabled.Any) return;
        Recommendation[] pros = [];
        if (enabled.Items && enabled.Strategy >= 2 && data.Mode == "ranked")
        {
            try { pros = await Meta.Pro(id, stop); }
            catch (Exception ex) when (AdviceView.Unavailable(ex)) { }
            if (adviceKey != (shown.GameId, id) || stop.IsCancellationRequested) return;
        }
        if (busy) { Feedback.Text = "Auto-import skipped during a manual action."; return; }
        await Run(async api =>
        {
            var options = new ImportOptions(enabled.Items && AutoItems.IsChecked == true,
                enabled.Runes && AutoRunes.IsChecked == true, enabled.Spells && AutoSpells.IsChecked == true, Flash, Strategy);
            Feedback.Text = await imports.Apply(api, shown, data, options, RiotSettings.LeagueFolder(), stop, pros);
        });
    }
}
