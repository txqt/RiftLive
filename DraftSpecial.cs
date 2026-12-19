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
        MayhemSource.Content = preferOpgg ? Lang.T("Draft.PreferOpgg") : Lang.T("Draft.PreferBlitz");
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
        if (s.Subset) PhaseLabel.Text = s.Mode + (s.Choosing ? Lang.T("Draft.ChampionSelectSuffix") : Lang.T("Draft.BuildSuffix"));
        else if (Meta.BotRift(s.QueueId)) PhaseLabel.Text = s.Mode + "  /  " + PhaseLabel.Text;
        SearchPanel.Visibility = When(!s.Subset && !s.Locked);
        ChoicePanel.Visibility = When(s.Choosing);
        SavedPanel.Visibility = When(!s.Choosing);
        DraftAdvice.Visibility = When(!s.Choosing && (s.Subset || s.Locked));
        NormalTeams.Visibility = When(!s.Subset);
        ShowOptions(s);
        LoadSkins(s);
        BenchSection.Visibility = When(s.BenchEnabled && Bench.HasItems);
        Damage.Text = History?.Estimate(s.MyTeam.Select(p => p.ChampionId), s.QueueId) ?? "";
        if (History != null && s.TheirTeam.Any(p => p.ChampionId > 0))
            Damage.Text += Lang.T("Draft.OpponentsPrefix") + History.Estimate(s.TheirTeam.Select(p => p.ChampionId), s.QueueId);
        Advice.SetAllies(s.MyTeam.Where(p => p.CellId != s.LocalPlayerCellId && p.ChampionId > 0).Select(p => p.ChampionId).ToArray());
        var id = s.Me?.ChampionId ?? 0;
        if (s.Locked && adviceKey != (s.GameId, id))
        {
            suggestion = null;
            adviceKey = (s.GameId, id);
            if (client != null) _ = Recommend(s, id);
        }
        else if (!s.Locked && adviceKey != null) { suggestion = null; adviceKey = null; Advice.Clear(); }
        // The overlay can only read cached stats, so warm every champion this player could end up on:
        // the assigned one and the bench (a swap is common in ARAM), not only once the pick is locked.
        if (s.Source == "aram-mayhem")
            foreach (var champion in new[] { id }.Concat((s.BenchChampions ?? []).Select(b => b.ChampionId)).Where(c => c > 0).Distinct())
                _ = MayhemAugment.Prefetch(champion, stop);
    }

    async Task GetTiers(DraftSession s, int request)
    {
        try
        {
            if (s.Source == "aram-mayhem") TierSource.Text = Lang.T("Draft.LoadingTiers");
            var rows = await Meta.Tiers(s.Source!, stop, preferOpgg);
            if (request == tierRequest) SetTiers(s, rows);
        }
        catch (Exception ex) when (AdviceView.Unavailable(ex))
        {
            if (request == tierRequest && session?.Source == "aram-mayhem") TierSource.Text = Lang.T("Draft.TiersUnavailable");
        }
    }

    public void SetTiers(DraftSession s, Standing[] standings)
    {
        if (session?.GameId != s.GameId || stop.IsCancellationRequested) return;
        if (s.Source == "aram-mayhem" && standings.Length > 0)
            TierSource.Text = Lang.T("Draft.Tiers", standings[0].Provider);
        foreach (var standing in standings) tiers[standing.Id] = standing;
        ShowOptions(session);
    }

    void ShowOptions(DraftSession s)
    {
        string Tier(int id) => tiers.TryGetValue(id, out var info) ? $"{info.Grade}  ·  #{info.Rank}" : "";
        Row Champion(int id) => new(id, Loadout.Champions.GetValueOrDefault(id)?.Name ?? Lang.T("Draft.ChampionId", id),
            Tier(id), Loadout.Champions.GetValueOrDefault(id));
        Option Ally(DraftPlayer p)
        {
            var row = TeamRow(p, s.LocalPlayerCellId, true);
            if (s.Subset) row = row with { Hint = (p == s.Me ? Lang.T("Draft.YouShort") : "") + Tier(p.ChampionId) };
            var (action, caption) = s.Contract(p.CellId)?.State switch
            {
                "AVAILABLE" => ("request", Lang.T("Draft.TradeRequest")), "RECEIVED" => ("accept", Lang.T("Draft.TradeAccept")),
                "SENT" => ("cancel", Lang.T("Draft.TradeCancel")), _ => ("", "")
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
        OfferHint.Text = s.Offers.Length == 0 ? Lang.T("Draft.WaitingChoices") :
            Lang.T("Draft.ConfirmCard") + (tiers.Count > 0 && s.Source != "aram-mayhem" ? Lang.T("Draft.TiersByOpgg") : "");
    }

    async void Special(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: Option target, IsEnabled: true } button || session is not { Active: true } shown || busy) return;
        var action = button.Content as string == "No" ? "decline" : target.Action;
        if (action == "") return;
        string prompt = action switch
        {
            "pick" => Lang.T("Draft.LockIn"), "request" => Lang.T("Draft.RequestTradeFor"), "accept" => Lang.T("Draft.AcceptTradeFor"),
            "cancel" => Lang.T("Draft.CancelTradeFor"), "decline" => Lang.T("Draft.DeclineTradeFor"), _ => Lang.T("Draft.SwapFor")
        };
        // Picking an offered champion needs no confirmation; the client rejects it out of turn anyway.
        if (!target.Direct && action != "pick" && MessageBox.Show(Window.GetWindow(this), Lang.T("Draft.SwapPrompt", prompt, target.Player.Title), "Rift Live",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        bool sent = false;
        await Run(async api =>
        {
            if (action == "pick") await api.Choose(shown, target.Target, true, stop);
            else await api.Swap(shown, target.Target, action, stop);
            sent = true;
            Feedback.Text = Lang.T("Draft.RequestSent");
        });
        if (sent && action == "bench") _ = WatchSwap(shown.GameId, target.Target, ++swapRequest);
    }

    int swapRequest;

    // The game can accept a bench swap and return the old champion a moment later; say so instead of silently reverting.
    async Task WatchSwap(long game, int target, int request)
    {
        try { await Task.Delay(4000, stop); }
        catch (OperationCanceledException) { return; }
        if (request != swapRequest || session is not { } now || now.GameId != game || now.Me?.ChampionId == target) return;
        Feedback.Text = Lang.T("Draft.SwapRefused");
    }

    void SelectRecommendation(Advice data, Recommendation row, bool pro)
    {
        if (session is not { Locked: true, Active: true } draft || draft.Me?.ChampionId != data.Id || data.Mode != draft.Source || busy) return;
        if (!data.CanImport || pro && data.Mode != "ranked")
        {
            Feedback.Text = Lang.T("Draft.ViewOnly");
            return;
        }
        if (row.Spells.Length == 2 && !pro)
        {
            var pair = Options.Arrange(row.Spells);
            SpellA.SelectedValue = pair[0];
            SpellB.SelectedValue = pair[1];
            Feedback.Text = Lang.T("Draft.PairSelected");
            return;
        }
        var build = Loadout.Suggested(data.Id, row.Items, []) with { Name = $"{row.Kind} · {Loadout.Champions[data.Id].Name}" };
        if (build.Items.Length == 0) { Feedback.Text = Lang.T("Draft.NoPurchasableItems"); return; }
        ShowBuilds(true);
        if (pro && row.Spells.Length == 2)
        {
            var pair = Options.Arrange(row.Spells);
            SpellA.SelectedValue = pair[0];
            SpellB.SelectedValue = pair[1];
        }
        Build.ItemsSource = Build.Items.Cast<PlayerBuild>().Prepend(build).ToArray();
        Build.SelectedIndex = 0;
        Feedback.Text = pro && row.Spells.Length == 2 ? Lang.T("Draft.ItemsAndSpellsSelected") :
            Lang.T("Draft.PurchasableItemsSelected");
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
            Advice.Source.Text = Lang.T("Draft.NoVerifiedGuide");
            return;
        }
        var lane = Meta.Lane(shown.Me?.AssignedPosition);
        var data = await Advice.Load(id, shown.Source, lane, stop, shown.QueueId);
        if (data != null && adviceKey == (shown.GameId, id)) ShowSuggestion(data);
        if (Meta.BotRift(shown.QueueId)) return;
        if (data != null && !data.AutoEligible && enabled.Any)
        {
            Feedback.Text = Lang.T("Draft.ViewOnlyMode");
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
        if (busy) { Feedback.Text = Lang.T("Draft.AutoImportSkipped"); return; }
        await Run(async api =>
        {
            var options = new ImportOptions(enabled.Items && AutoItems.IsChecked == true,
                enabled.Runes && AutoRunes.IsChecked == true, enabled.Spells && AutoSpells.IsChecked == true, Flash, Strategy);
            Feedback.Text = await imports.Apply(api, shown, data, options, RiotSettings.LeagueFolder(), stop, pros);
        });
    }
}
