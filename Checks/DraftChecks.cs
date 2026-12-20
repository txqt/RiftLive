using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RiftLive;

static class DraftChecks
{
    static void Check(bool ok)
    {
        if (!ok) throw new Exception("Draft check failed");
    }

    static void Reject(Func<Task> action)
    {
        try { action().GetAwaiter().GetResult(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Stale or invalid action not rejected");
    }

    static DraftSession Session(string type, int hover = 0) => new(9487, 0,
        [new(0, hover, 103, "Middle", 4, 14), new(1, 64, 0, "Jungle", 4, 11),
         new(2, 0, 0, "Top", 0, 0), new(3, 0, 0, "Bottom", 0, 0), new(4, 0, 0, "Support", 0, 0)],
        [new(5, 61, 0, "", 0, 0), new(6, 0, 0, "", 0, 0)],
        [[new(4, 0, type, true, false, hover)]], new("BAN_PICK", 23000), new([99], [222]));

    public static void Run(MainWindow window, Action<string, int, int> render)
    {
        var plan = new ClassicPlan();
        var fury = new ListingRow("Fury", "", null, 512, 4);
        var tierTwo = new ListingRow("Blast", "", null, 523, 4);
        Check(!plan.Change(tierTwo, 1));
        for (int n = 0; n < 4; n++) Check(plan.Change(fury, 1));
        Check(!plan.Change(fury, 1) && plan.Change(tierTwo, 1) && !plan.Change(fury, -1));
        Check(plan.Change(tierTwo, -1) && plan.Change(fury, -1));
        var dependency = new ClassicPlan();
        var requires = new ListingRow("Arcane Knowledge", "", null, 533, 1, 523);
        for (int n = 0; n < 4; n++) Check(dependency.Change(fury, 1));
        for (int n = 0; n < 4; n++) Check(dependency.Change(tierTwo with { Name = "Other", MasteryId = 522 }, 1));
        Check(!dependency.Change(requires, 1));
        for (int n = 0; n < 4; n++) Check(dependency.Change(tierTwo, 1));
        Check(dependency.Change(requires, 1) && !dependency.Change(tierTwo, -1));
        Check(dependency.Change(requires, -1) && dependency.Change(tierTwo, -1) && !dependency.Change(requires, 1));
        var rune = new ListingRow("Quintessence of Energy", "+6 Energy");
        for (int n = 0; n < 3; n++) Check(plan.Change(rune, 1));
        Check(!plan.Change(rune with { Name = "Quintessence of Life" }, 1));
        var mock = new Fake();
        using var http = new HttpClient(mock) { BaseAddress = new Uri("https://127.0.0.1:9999/") };
        var api = new LeagueClient(http);
        var token = CancellationToken.None;
        var ready = api.GetReady(token).GetAwaiter().GetResult();
        Check(mock.Writes == 0 && ready.Pending);
        api.Respond(ready, true, token).GetAwaiter().GetResult();
        Check(mock.Path.EndsWith("ready-check/accept") && mock.Method == HttpMethod.Post);
        api.Respond(ready, false, token).GetAwaiter().GetResult();
        Check(mock.Path.EndsWith("ready-check/decline"));
        mock.Ready = ready with { PlayerResponse = "Accepted" };
        Reject(() => api.Respond(ready, true, token));
        mock.Ready = ready with { GameId = 29 };
        Reject(() => api.Respond(ready, false, token));
        Check(mock.Writes == 2);
        var liveReady = new ReadyCheck("InProgress", "None", null, 4);
        Check(liveReady.SameInvitation(liveReady with { Timer = 7 }));
        mock.Ready = liveReady with { Timer = 0 };
        Reject(() => api.Respond(liveReady, true, token));
        Check(!(liveReady with { SuppressUx = true }).Pending && mock.Writes == 2);
        var popup = new ReadyWindow();
        int replies = 0;
        popup.Answer += yes => { Check(yes); replies++; };
        foreach (var name in new[] { "Accept", "Decline" })
            ((Button)popup.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(replies == 1);
        popup.Close();

        Check(!(liveReady with { GameId = 0 }).SameInvitation(liveReady with { GameId = 0, Timer = 1 }));
        var pick = mock.Current;
        Reject(() => api.Choose(pick, 103, false, token));
        mock.Phase = "ChampSelect";
        var draft = (DraftPane)window.FindName("Draft");
        draft.ShowDraft(pick);
        Check(((RadioButton)window.FindName("DraftTab")).IsChecked == true);
        ((TextBox)draft.FindName("Query")).Text = "Ahri";
        var choices = (ListBox)draft.FindName("Results");
        Check(choices.Items.Count == 1);
        choices.SelectedIndex = 0;
        Check(((Button)draft.FindName("Pick")).IsEnabled && !((Button)draft.FindName("Commit")).IsEnabled);
        api.Choose(pick, 103, false, token).GetAwaiter().GetResult();
        Check(mock.Method == HttpMethod.Patch && !mock.Data.GetProperty("completed").GetBoolean());
        Reject(() => api.Choose(pick, 103, true, token));
        Reject(() => api.Choose(pick, 67, false, token));
        Reject(() => api.Choose(pick, 99, false, token));
        mock.Current = pick with { GameId = 200 };
        Reject(() => api.Choose(pick, 103, false, token));
        mock.Current = pick with { Timer = new("BAN_PICK", 0) };
        Reject(() => api.Choose(pick, 103, false, token));
        mock.Current = pick with { LocalPlayerCellId = 1 };
        Reject(() => api.Choose(pick, 103, false, token));
        var ban = mock.Current = Session("ban");
        Reject(() => api.Choose(pick, 103, false, token));
        Check(mock.Writes == 3);
        draft.ShowDraft(ban);
        choices.SelectedIndex = 0;
        Check(((Button)draft.FindName("Commit")).Content.ToString() == "Ban");
        api.Choose(ban, 103, true, token).GetAwaiter().GetResult();
        Check(mock.Data.GetProperty("completed").GetBoolean() && mock.Path.EndsWith("/actions/4"));
        var hover = mock.Current = Session("pick", 103);
        draft.ShowDraft(hover);
        choices.SelectedIndex = 0;
        Check(((Button)draft.FindName("Commit")).IsEnabled);
        api.Choose(hover, 103, true, token).GetAwaiter().GetResult();
        Check(mock.Path.EndsWith("/actions/4") && mock.Data.GetProperty("championId").GetInt32() == 103);
        api.SetSpells(hover, 4, 12, token).GetAwaiter().GetResult();
        Check(mock.Path.EndsWith("/my-selection") && mock.Data.GetProperty("spell2Id").GetInt32() == 12);
        Reject(() => api.SetSpells(hover, 4, 4, token));
        Reject(() => api.SetSpells(hover, 4, 9999, token));

        var build = new PlayerBuild("Mage mid", "Ahri", ["3089", "3020", "", "", "", ""], "Sorcery", "Domination",
            ["r8229", "r8226", "r8210", "r8237", "r8139", "", "r8106"]);
        var saved = (ComboBox)draft.FindName("Build");
        saved.ItemsSource = new[] { build };
        saved.SelectedIndex = 0;
        Check(((Button)draft.FindName("AddPage")).IsEnabled);
        render("draft", 1104, 729);
        render("draft-small", 944, 590);
        api.CreatePage(hover, build, [5008, 5008, 5011], token).GetAwaiter().GetResult();
        Check(mock.Method == HttpMethod.Post && mock.Path == "/lol-perks/v1/pages" &&
              mock.Data.GetProperty("selectedPerkIds").GetArrayLength() == 9);
        Reject(() => api.CreatePage(hover, build with { Champion = "Sona" }, [5008, 5008, 5011], token));
        Reject(() => api.CreatePage(hover, build, [5011, 5008, 5011], token));
        Check(mock.Writes == 7);
        var temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            Loadout.AddItems(temp, hover, build);
            var path = Directory.GetFiles(temp, "*.json", SearchOption.AllDirectories).Single();
            var content = File.ReadAllText(path);
            Check(content.Contains("3089") && content.Contains("3020"));
            Reject(() => { Loadout.AddItems(temp, hover, build); return Task.CompletedTask; });
            Check(File.ReadAllText(path) == content);
            var one = build with { Name = "Auto A" };
            var two = build with { Name = "Auto B" };
            Loadout.Install(temp, hover, [one, two]);
            var files = Directory.GetFiles(temp, "RiftLive-auto-*.json", SearchOption.AllDirectories);
            Check(files.Length == 2 && files.Count(f => File.ReadAllText(f).Contains("\"priority\":true")) == 1);
            File.WriteAllText(files[0], "customized");
            Loadout.Install(temp, hover, [build]);
            Check(File.ReadAllText(files[0]) == "customized" && !File.Exists(files[1]) && File.ReadAllText(path) == content);
        }
        finally { Directory.Delete(temp, true); }
        var mayhem = mock.Current = pick with { QueueId = 2400, AllowSubsetChampionPicks = true, BenchEnabled = true };
        var cards = api.Session(token).GetAwaiter().GetResult();
        Check(cards.Choosing && !cards.Locked && cards.Offers.SequenceEqual(new[] { 104, 105, 34 }));
        draft.ShowDraft(cards);
        Check(((ItemsControl)draft.FindName("Offers")).Items.Count == 3 &&
              ((Border)draft.FindName("SearchPanel")).Visibility == Visibility.Collapsed);
        foreach (var field in new[] { "AutoItems", "AutoSpells", "AutoRunes" })
            Check(((CheckBox)draft.FindName(field)).IsChecked == false);
        var source = (Button)draft.FindName("MayhemSource");
        Check(source.Visibility == Visibility.Visible && (string)source.Content == "Prefer: Blitz.gg");
        Check(((TextBlock)draft.FindName("TimeLeft")).Foreground is SolidColorBrush timeBrush && timeBrush.Color == Palette.Color("Accent.Teal"));
        draft.SetTiers(cards, [new(104, "", 0, 1, null, null) { Grade = "S", Provider = "Blitz.gg" }]);
        var tierSource = (TextBlock)draft.FindName("TierSource");
        Check(tierSource.Text == "Tiers: Blitz.gg");
        source.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check((string)source.Content == "Prefer: OP.GG" && tierSource.Text == "");
        draft.SetTiers(cards, [new(104, "", 1, 1, 54, 8)]);
        Check(tierSource.Text == "Tiers: OP.GG");
        render("mayhem", 944, 590);
        Reject(() => api.Choose(cards, 103, true, token));
        mock.Subset = [104, 105];
        Reject(() => api.Choose(cards, 34, true, token));
        mock.Subset = cards.Offers;
        api.Choose(cards, 34, true, token).GetAwaiter().GetResult();
        Check(mock.Data.GetProperty("championId").GetInt32() == 34 && mock.Data.GetProperty("completed").GetBoolean());
        var locked = mock.Current = mayhem with
        {
            MyTeam = [pick.Me with { ChampionId = 34 }, pick.MyTeam[1]],
            Actions = [[pick.Turn with { Completed = true, IsInProgress = false, ChampionId = 34 }]],
            BenchChampions = [new(105, false)], Trades = [new(24, 1, "AVAILABLE")]
        };
        draft.ShowDraft(locked);
        Check(locked.Locked && !locked.Choosing && ((Border)draft.FindName("ChoicePanel")).Visibility == Visibility.Collapsed);
        Check(((ItemsControl)draft.FindName("Bench")).Items.Count == 1);
        api.Swap(locked, 105, "bench", token).GetAwaiter().GetResult();
        Check(mock.Path.EndsWith("/bench/swap/105"));
        api.Swap(locked, 1, "request", token).GetAwaiter().GetResult();
        Check(mock.Path.EndsWith("/champion-swaps/24/request"));
        Reject(() => api.Swap(locked, 1, "accept", token));
        Reject(() => api.Swap(locked, 34, "bench", token));
        mock.Current = locked with { BenchChampions = [], Trades = [new(99, 1, "AVAILABLE")] };
        Reject(() => api.Swap(locked, 1, "request", token));
        Reject(() => api.Swap(locked, 105, "bench", token));
        var incoming = mock.Current = locked with { Trades = [new(77, 1, "RECEIVED")] };
        api.Swap(incoming, 1, "accept", token).GetAwaiter().GetResult();
        Check(mock.Path.EndsWith("/champion-swaps/77/accept"));
        api.Swap(incoming, 1, "decline", token).GetAwaiter().GetResult();
        Check(mock.Path.EndsWith("/champion-swaps/77/decline"));
        mock.Current = locked with { MyTeam = [locked.Me with { ChampionId = 105 }, pick.MyTeam[1]] };
        Reject(() => api.SetSpells(locked, 4, 6, token));
        Check(mock.Writes == 12);
        var sent = mock.Current = locked with { Trades = [new(78, 1, "SENT")] };
        api.Swap(sent, 1, "cancel", token).GetAwaiter().GetResult();
        Check(mock.Path.EndsWith("/champion-swaps/78/cancel") && mock.Writes == 13);
        mock.Phase = "Lobby";
        Reject(() => api.Swap(sent, 1, "cancel", token));
        Reject(() => api.SetSpells(sent, 4, 6, token));
        mock.Phase = "ChampSelect";
        var sample = Meta.Parse("""
            <title>Anivia Build Patch 16.24</title> "modeType":"aram_mayhem"
            <table><caption>Builds Table</caption><tr><td><img src="/item/3118.png"/></td><td>12% 54 games 50%</td></tr></table>
            <table><caption>SummonerSpells Table</caption><tr><td><img alt="Flash"/><img alt="Ghost"/></td></tr></table>
            <table><caption>SkillOrder Table</caption><tr><td>E Q W Q W E E E R E Q E Q R Q Q W W</td></tr></table>
            "selectedPerkIds":[8112,8126,8140,8105,8009,8014,5005,5008,5001]
            """, 34, "aram-mayhem");
        Check(sample.Rows[0].Win == 50 && sample.Build.Items.Single() == "3118" && sample.Spells.SequenceEqual(new[] { 4, 6 }));
        Check(sample.Rows.Last().Skills.Contains("1–18") && sample.Rows[0].Pick == 12);
        var options = sample with { Rows = [sample.Rows[0], sample.Rows[0] with { Pick = 20, Win = 41 },
            sample.Rows[0] with { Pick = 1, Win = 60 }, sample.Rows[1]] };
        var view = new AdviceView();
        view.Show(options);
        var buildCards = (ItemsControl)view.FindName("Cards");
        var sort = (ComboBox)view.FindName("Sort");
        Check(buildCards.Items.Count == 2 && ((Recommendation)buildCards.Items[0]).Pick == 12);
        sort.SelectedIndex = 1;
        Check(((Recommendation)buildCards.Items[0]).Win == 60);
        sort.SelectedIndex = 2;
        Check(((Recommendation)buildCards.Items[0]).Pick == 20 && ((Recommendation)buildCards.Items[3]).Kind == "Spells");
        Console.WriteLine("WPF build sort: source first per kind, highest win rate, highest pick rate with group order preserved.");
        Loadout.Page(locked, sample.Build, sample.Perks[6..]);
        var styleData = new { data = new[] { new { queue_id = 450, champion_id = 34, patch = "16.24",
            name_tags = new[] { "AP" }, games = 34, adjusted_win_rate = 0.53, match_up_champion_id = "ALL",
            individual_position = "ALL", coreItems = new[] { new { games = 10, itemIds = "3157,3118" } },
            summonerSpells = new[] { new { games = 20, summonerSpellIds = new[] { 4, 6 } } },
            skillOrders = new[] { new { games = 9, skillOrder = new[] { 1,2,3,3,3,4,3,1,3,1,4,1,1,2,2,4,2,2 } } } } } };
        var payload = JsonSerializer.Serialize(new { body = JsonSerializer.Serialize(styleData) });
        var pageHtml = $"<script type=\"application/json\" data-url=\"champion_builds_tags\">{payload}</script>";
        var aram = sample with { Mode = "aram", Queue = 450 };
        Check(Meta.ParseStyles(pageHtml, aram).Single().Rows.Length == 3);
        Check(Meta.ParseStyles(pageHtml, sample with { Queue = 2400 }).Length == 0);
        Check(Meta.ParseStyles(pageHtml, aram with { Patch = "16.23" }).Length == 0);
        Check(Meta.ParseStyles(pageHtml, aram with { Id = 103 }).Length == 0);
        Console.WriteLine("Playstyle guard: queue 450 accepted in ARAM only, rejected for Mayhem 2400, wrong patch and wrong champion.");
        Check(LeagueClient.CorruptStorage(new IOException("", unchecked((int)0x80070570))) &&
            LeagueClient.CorruptStorage(new IOException("", unchecked((int)0x80070571))) &&
            !LeagueClient.CorruptStorage(new FileNotFoundException()) &&
            !LeagueClient.CorruptStorage(new IOException("", unchecked((int)0x80070020))));
        var failures = new (Exception Error, FailureKind Kind)[]
        {
            (new OperationCanceledException(), FailureKind.Cancelled),
            (new ObjectDisposedException("client"), FailureKind.ClientGone),
            (new HttpRequestException(), FailureKind.Unavailable),
            (new JsonException(), FailureKind.Malformed),
            (new FormatException(), FailureKind.Malformed),
            (new System.Text.RegularExpressions.RegexMatchTimeoutException("html", "x", TimeSpan.FromSeconds(1)), FailureKind.Malformed),
            (new IOException(), FailureKind.Storage),
            (new UnauthorizedAccessException(), FailureKind.Storage),
            (new InvalidOperationException(), FailureKind.Rejected),
            (new ArgumentException(), FailureKind.Unexpected)
        };
        Check(failures.All(f => Failure.Kind(f.Error) == f.Kind));
        Check(Failure.Expected(new HttpRequestException()) && !Failure.Expected(new ArgumentException()) &&
            Failure.Missing(new ObjectDisposedException("client")) && !Failure.Missing(new InvalidOperationException()) &&
            Failure.Web(new FormatException()) && !Failure.Web(new IOException()));
        Console.WriteLine("Failure taxonomy: disposed client is not a rejection; web, missing and expected sets agree.");
        Console.WriteLine("Windows corruption errors 1392/1393 distinguished from absent or busy League files.");
        var imports = new AutoImport();
        var all = new ImportOptions(true, true, true);
        Check((all with { Flash = 2 }).Arrange([4, 6]).SequenceEqual(new[] { 6, 4 }));
        Check((all with { Flash = 1 }).Arrange([6, 4]).SequenceEqual(new[] { 4, 6 }));
        Check((all with { Flash = 1 }).Arrange([12, 6]).SequenceEqual(new[] { 12, 6 }));
        var pro = new Recommendation("Pro", ["3089", "3020"], [], "", "", null) { Patch = sample.Patch, Position = "mid", Opponent = 61 };
        Check(AutoImport.Sets(sample with { Lane = "mid" }, 2, [pro]).Length == 2);
        Check(AutoImport.Sets(sample with { Lane = "top" }, 2, [pro]).Length == 1);
        string Apply(DraftSession frame, Advice data, ImportOptions options) =>
            imports.Apply(api, frame, data, options, temp, token).GetAwaiter().GetResult();
        mock.Current = locked;
        foreach (var queue in new[] { 870, 880, 890 })
        {
            var botDraft = locked with { QueueId = queue };
            var guide = sample with { Mode = "ranked", Queue = queue };
            Check(botDraft.Source == "ranked" && guide.CanImport && !guide.AutoEligible && guide.Source.Contains("Manual import only"));
            Check(Apply(botDraft, guide, all) == "" && Apply(botDraft, guide with { Queue = 0 }, all) == "");
        }
        Check(Queues.ModeFor(4320) == "classic" && Queues.ModeFor(3140) == null && mock.Writes == 13 && !Directory.Exists(temp));
        Console.WriteLine("Co-op 870/880/890: Ranked source, manual only. Auto blocked including unspecified guide queue. Classic and Practice unchanged.");
        Check(Apply(locked, sample, new(false, false, false)) == "");
        Check(Apply(locked, sample with { Mode = "ranked" }, all) == "");
        Check(Apply(locked, sample with { Id = 105 }, all) == "");
        Check(Apply(locked, sample with { Queue = 450 }, all) == "");
        try { Meta.Parse("\"modeType\":\"aram\"", 34, "aram-mayhem"); throw new Exception("Accepted ARAM as Mayhem"); }
        catch (FormatException) { }
        Check(Apply(cards, sample, all) == "");
        Check(mock.Writes == 13 && !Directory.Exists(temp));
        try
        {
            var unavailable = Path.GetTempFileName();
            try
            {
                var failed = new AutoImport().Apply(api, locked, sample, all, unavailable, token).GetAwaiter().GetResult();
                Check(failed.Contains("remaining imports stopped") && mock.Writes == 13 && new FileInfo(unavailable).Length == 0);
                Console.WriteLine("Unavailable item folder: no rune or spell writes after file failure; original file untouched.");
            }
            finally { File.Delete(unavailable); }
            string applied = Apply(locked, sample, all);
            Check(applied.Contains("Runes applied") && applied.Contains("Spells applied") && mock.Writes == 15);
            Check(Directory.GetFiles(temp, "*.json", SearchOption.AllDirectories).Length == 1);
            Check(Apply(locked, sample, all) == "" && mock.Writes == 15);
            var changed = locked with { GameId = locked.GameId + 1 };
            Check(Apply(changed, sample, all).Contains("not confirmed") && mock.Writes == 15);
            mock.Current = changed with { GameId = changed.GameId + 1 };
            Check(Apply(mock.Current, sample, new(false, false, true)) == "Spells applied" && mock.Writes == 16);
        }
        finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
        source.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check((string)source.Content == "Prefer: Blitz.gg");
        draft.SetTiers(locked, [new(105, "", 1, 2, 53, 7)]);
        Check(tierSource.Text == "Tiers: OP.GG");
        draft.ShowSuggestion(sample);
        Check(((ComboBox)draft.FindName("Build")).Items.Count > 0);
        render("mayhem-build", 1104, 729);
        ((CheckBox)window.FindName("FocusOnLock")).IsChecked = true;
        var otherTab = (RadioButton)window.FindName("LiveTab");
        otherTab.IsChecked = true;
        draft.ShowDraft(cards with { GameId = 700 });
        Check(otherTab.IsChecked == true);
        draft.ShowDraft(locked with { GameId = 700 });
        Check(((RadioButton)window.FindName("DraftTab")).IsChecked == true);
        otherTab.IsChecked = true;
        draft.ShowDraft(locked with { GameId = 700, MyTeam = [locked.Me with { ChampionId = 105 }] });
        Check(otherTab.IsChecked == true);
        var coop = locked with { GameId = 701, QueueId = 880, AllowSubsetChampionPicks = false, BenchEnabled = false,
            MyTeam = [locked.Me with { Spell1Id = 4, Spell2Id = 6 }] };
        draft.ShowDraft(coop);
        draft.ShowSuggestion(sample with { Mode = "ranked", Queue = coop.QueueId });
        foreach (string action in new[] { "AddItems", "AddPage", "ApplySpells" })
            Check(((Button)draft.FindName(action)).IsEnabled);
        Check(((ComboBox)draft.FindName("Build")).SelectedItem is PlayerBuild { Champion: "Anivia" });
        Console.WriteLine("Co-op 880 WPF fixture: Anivia selected, manual items, runes and spells enabled after lock.");
        var skinSession = mock.Current = Session("pick", 103);
        draft.ShowDraft(skinSession);
        var carousel = api.Skins(token).GetAwaiter().GetResult();
        Check(SkinPicks.Owned(carousel).Select(s => s.Id).SequenceEqual([103000, 103001]));
        Check(carousel[0].TileAsset == "/lol-game-data/assets/v1/champion-tiles/103/103000.jpg");
        api.SelectSkin(skinSession, 103001, token).GetAwaiter().GetResult();
        Check(mock.Path.EndsWith("/my-selection") && mock.Data.GetProperty("selectedSkinId").GetInt32() == 103001);
        Console.WriteLine("Skin carousel: only owned, enabled skins are offered; the chosen skin is applied to the client.");
        Console.WriteLine("Passed: focus once on lock; Classic prerequisite and removal guards; zero-ID ready timer; cancel trade and stale phase rejection.");
        Console.WriteLine("Ready check, standard draft, subset cards, swap contracts, loadouts, public build parser and stale-action guards passed.");
    }

    class Fake : HttpMessageHandler
    {
        public int[] Subset = [104, 105, 34];
        public CarouselSkin[] Skins =
        [
            new(103000, "Ahri", 103, false, true, new(true)),
            new(103001, "Dynasty Ahri", 103, false, false, new(true)),
            new(103002, "Midnight Ahri", 103, false, false, new(false)),
            new(103003, "Disabled Ahri", 103, true, false, new(true)),
        ];
        public DraftSession Current = Session("pick");
        public string Phase = "ReadyCheck";
        public ReadyCheck Ready = new("InProgress", "None", 12);
        public int Writes;
        public string Path = "";
        public HttpMethod Method;
        public JsonElement Data;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string path = request.RequestUri.AbsolutePath;
            if (request.Method == HttpMethod.Get)
            {
                object body = path switch
                {
                    "/lol-gameflow/v1/gameflow-phase" => Phase,
                    "/lol-matchmaking/v1/ready-check" => Ready,
                    "/lol-champ-select/v1/session" => Current,
                    "/lol-lobby-team-builder/champ-select/v1/subset-champion-list" => Subset,
                    "/lol-champ-select/v1/skin-carousel-skins" => Skins,
                    "/lol-champ-select/v1/pickable-champion-ids" or "/lol-champ-select/v1/bannable-champion-ids" => new[] { 103, 99 },
                    _ => throw new Exception("Unexpected draft read.")
                };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
            }
            Method = request.Method;
            Path = path;
            Writes++;
            if (request.Content != null) Data = await request.Content.ReadFromJsonAsync<JsonElement>(token);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
    }
}
