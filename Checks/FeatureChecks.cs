using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RiftLive;

static class FeatureChecks
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    public static void Run(MainWindow window, Action<string, int, int> render)
    {
        Check(Meta.ModeFor(480) == "ranked" && Meta.ModeFor(710) == "ranked" && Meta.ModeFor(1750) == "arena", "Queue guides");
        var overlayMatch = Match.Parse(App.Read("demo.json"));
        Check(overlayMatch.Teams.SelectMany(t => t.Players).Any(p => p.CopyName.Contains('#')), "Player names copy the Riot ID tag");
        var overlayFit = Overlay.Fit(100, 50, 1920, 1080, 1.5);
        Check(overlayFit.Left == 100 / 1.5 && overlayFit.Width == 1280 && overlayFit.Height == 720,
            "Overlay should follow the game window at its DPI");
        var nextAdvice = new Advice(1, "ranked", "16.24", [new Recommendation("Core", ["3089", "3020"], [], "", "", null)], [], []);
        Check(LiveTips.NextItem(nextAdvice, [3089])?.Id == "3020" && LiveTips.NextItem(nextAdvice, [3089, 3020]) == null
            && LiveTips.NextItem(null, []) == null, "Next item skips owned items");
        var enemy = new Match("Summoner's Rift", "Classic", "10:00", [new Team("Blue team", "#75B6FF", []),
            new Team("Red team", "#FF8291", [new Player("Enemy", "Ahri", 10, new Scores(8, 1, 4, 100), 20, null, false) { ChampionId = 103 }])],
            null, "500");
        Check(LiveTips.EnemySummary(enemy).Contains("Ahri 8/1/4"), "Enemy summary names the fed enemy");
        var debounce = new AugmentWatch.Debounce();
        var first = new AugmentReading(new Augment(999, "Test", "", "Gold"), new Rect(10, 10, 100, 20));
        var second = new AugmentReading(new Augment(998, "Other", "", "Silver"), new Rect(10, 10, 100, 20));
        Check(debounce.Feed([first]) is { Length: 1 } && debounce.Feed([first]) == null,
            "Debounce shows once and ignores repeats");
        Check(debounce.Feed([second]) is { Length: 1 }, "New offer replaces the shown one");
        Check(debounce.Feed([]) == null && debounce.Feed([]) is { Length: 0 } && !debounce.Showing,
            "Debounce clears after two empty reads");
        var patient = new AugmentWatch.Debounce(2, 3);
        Check(patient.Feed([first]) == null && patient.Feed([first]) is { Length: 1 }, "Debounce can wait for a repeated read");
        Console.WriteLine("Overlay: DPI-scaled game window placement, next item, enemy summary and augment debounce.");
        var ratingGame = new FinishedGame(1, 420, "CLASSIC", 1800, [
            new FinishedPlayer(1, 103, 100, new Totals(true, 12, 2, 8, 15000, 200, 10, 30000, 20000, 9000, 1000, 12000, 0, 500, 40, 0, 0, 0, 0, 0, 0, 0)),
            new FinishedPlayer(2, 105, 100, new Totals(true, 2, 8, 6, 9000, 100, 5, 12000, 8000, 4000, 0, 15000, 0, 0, 20, 0, 0, 0, 0, 0, 0, 0)),
            new FinishedPlayer(3, 34, 200, new Totals(false, 9, 4, 3, 13000, 180, 8, 26000, 3000, 23000, 0, 11000, 0, 0, 30, 0, 0, 0, 0, 0, 0, 0)),
            new FinishedPlayer(4, 99, 200, new Totals(false, 1, 7, 2, 8000, 80, 2, 9000, 6000, 3000, 0, 14000, 0, 0, 10, 0, 0, 0, 0, 0, 0, 0))]);
        var rating = Ratings.Labels(ratingGame);
        Check(rating[1] == "MVP" && rating[3] == "SVP" && rating.Count == 4 && rating.Values.Distinct().Count() == 4,
            "MVP/SVP and top ranking");
        var rankedResult = Result.Create(ratingGame, ratingGame.Participants[0]);
        Check(rankedResult.Game.Participants.Count(p => p.Badge.StartsWith("MVP")) == 1 &&
            rankedResult.Game.Participants.Count(p => p.Badge.StartsWith("SVP")) == 1, "Match details rank MVP and SVP");
        Console.WriteLine("Ratings: MVP on the winning side, SVP on the losing side, remaining players numbered.");

        Check(Augment.All.Length >= 500 && Augment.All.All(a => a.Name != "" && a.Rarity != ""), "Augment data");
        Check(Augment.Find(1205) is { Rarity: "Silver", Vietnamese: "THÍCH ỨNG" } && Augment.Named(["ADAPt"]).Single().Color == "#C0C8D4",
            "Augment rarity and chip color");
        Check(Augment.Find(1205)?.IconUrl == "https://raw.communitydragon.org/latest/plugins/rcp-be-lol-game-data/global/default/assets/ux/cherry/augments/icons/adapt_small.png",
            "Augment icon URL collapses the repeated asset root");
        Check(Augment.Named(["not a real augment"]).Single() is { Id: 0, Rarity: "", Name: "not a real augment" },
            "Unknown augment name should be kept as text");
        Console.WriteLine($"Augments: {Augment.All.Length} names with rarity; unknown names fall back to text.");
        var mayhem = MayhemAugment.Parse("""
            {"top":{"kPrismatic":[{"id":1054,"g":500,"wr":0.52,"pick":0.05,"score":0.03}],"kSilver":[{"id":1205,"g":400,"wr":0.49,"pick":0.02,"score":0.01},{"id":99999,"g":50,"wr":0.9,"pick":0.1,"score":0.09}]}}
            """);
        Check(mayhem.Length == 2 && mayhem[0].Rarity == "Prismatic" && mayhem[1].Name == "ADAPt" &&
            mayhem[1].Line.Contains("49.0% win"), "Mayhem augment picks ranked by score, thin samples dropped");
        var pool = Enumerable.Range(1, 10).Select(i => new MayhemAugment(i, "Gold", 100, 0.5, 0.1, i / 10.0)).ToArray();
        Check(pool[9].Grade(pool) == "S" && pool[4].Grade(pool) == "B" && pool[0].Grade(pool) == "D" &&
            new MayhemAugment(99, "Gold", 1, 0, 0, 0).Grade([]) == "?", "Absolute augment grade from the champion pool");
        var ocrRows = AugmentReader.SameRow([
            new(Augment.All[0], new Rect(500, 432, 100, 19)),
            new(Augment.All[1], new Rect(800, 434, 100, 19)),
            new(Augment.All[2], new Rect(693, 475, 200, 22)),
            new(Augment.All[3], new Rect(624, 638, 600, 24))]);
        Check(ocrRows.Length == 2 && ocrRows.All(r => r.Bounds.Y < 440), "OCR row filter drops stray matches");
        Console.WriteLine("ARAM Mayhem: augment picks ranked, low-sample augments dropped; absolute grades; stray OCR rows dropped.");
        Check(AugmentReader.Match("ADAPt")?.Name == "ADAPt" && AugmentReader.Match("THÍCH ỨNG")?.Id == 1205 && AugmentReader.Match("Master of Duality")?.Name == "Master of Duality"
            && AugmentReader.Match("qqqq zzzz") == null, "OCR augment names matched, nonsense rejected");
        var canvas = new Grid { Width = 1280, Height = 720, Background = Brushes.Black };
        canvas.Children.Add(new TextBlock
        {
            Text = "Master of Duality", FontSize = 28, Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        });
        canvas.Measure(new Size(1280, 720));
        canvas.Arrange(new Rect(0, 0, 1280, 720));
        var rendered = new RenderTargetBitmap(1280, 720, 96, 96, PixelFormats.Pbgra32);
        rendered.Render(canvas);
        rendered.Freeze();
        var recognized = AugmentReader.Recognize(rendered, 1, default).GetAwaiter().GetResult();
        Check(recognized.Any(r => r.Augment.Name == "Master of Duality"), "OCR reads a rendered augment name");
        Console.WriteLine($"OCR pipeline: rendered card read as {string.Join(", ", recognized.Select(r => r.Augment.Name))}.");
        var ocrEngine = Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages();
        Console.WriteLine("Windows OCR: " + (ocrEngine == null ? "unavailable" : ocrEngine.RecognizerLanguage.LanguageTag +
            ", max " + Windows.Media.Ocr.OcrEngine.MaxImageDimension + " px"));
        var data = JsonNode.Parse(App.Read("demo.json"));
        data["gameData"]["gameMode"] = "PRACTICETOOL";
        var practicePlayers = data["allPlayers"].AsArray();
        practicePlayers.Add(JsonNode.Parse("""{"isBot":true,"team":"CHAOS","championName":"","rawChampionName":"","items":{"error":"Unable to find player"},"scores":{"error":"Unable to find player"}}"""));
        var practiceFeed = Match.Parse(data.ToJsonString());
        Check(practiceFeed.Me != null && practiceFeed.Teams.Sum(t => t.Players.Length) == practicePlayers.Count - 1,
            "Practice placeholders should not drop the live match");
        var practiceSnapshot = new Recap(practiceFeed with { MyItems = [2510, 3089, 3152, 3146, 4646, 4645, 3340] }, "", new());
        Check(practiceSnapshot.Notice.Contains("Practice Tool") && practiceSnapshot.Items.Length == 7 &&
            practiceSnapshot.Items.Last().Name == "Stealth Ward", "Last observed practice inventory");
        Console.WriteLine("Practice snapshot: all seven observed item IDs resolve; no official result implied.");
        practicePlayers[^1]["isBot"] = false;
        try { Match.Parse(data.ToJsonString()); throw new Exception("Missing human champion accepted"); }
        catch (JsonException) { }
        practicePlayers.RemoveAt(practicePlayers.Count - 1);
        Console.WriteLine("Practice: unnamed bot placeholders ignored; missing human champion still rejected.");
        data["gameData"]["gameMode"] = "CHERRY";
        data["gameData"]["mapNumber"] = 30;
        var players = data["allPlayers"].AsArray();
        var seed = players[1].DeepClone();
        while (players.Count < 18) players.Add(seed.DeepClone());
        for (int i = 0; i < players.Count; i++) players[i]["playerSubteamId"] = i / 3 + 1;
        players[2]["scores"]["assists"] = 4;
        var game = Match.Parse(data.ToJsonString());
        Check(game.Teams.Length == 6 && game.Teams.All(t => t.Players.Length == 3) && game.Me != null &&
            game.TeamKills == game.Teams[0].Kills && game.Participation != "—", "Arena scoreboard");
        ((RadioButton)window.FindName("LiveTab")).IsChecked = true;
        window.Display(game);
        render("arena", 1104, 729);
        Check(((ItemsControl)window.FindName("ArenaBoard")).Items.Count == 6, "Arena render");
        players[17]["playerSubteamId"] = 0;
        var partial = Match.Parse(data.ToJsonString(), new Dictionary<int, int> { [254] = 1 });
        Check(partial.Teams.Length == 7 && partial.Participation == "—" && partial.Teams.All(t => t.Totals == "—"),
            "A repeated Vi cannot inherit a loading squad; hide incomplete team aggregates");
        Console.WriteLine("Live Arena: ambiguous mirrored champion unassigned, team KDA and KP withheld.");
        foreach (var player in players) player["playerSubteamId"] = 0;
        Check(Match.Parse(data.ToJsonString()).Participation == "—", "No guessed Arena teams");

        var rows = Enumerable.Range(0, 18).Select(i => new FinishedPlayer(i + 1, i + 1, 100,
            JsonSerializer.Deserialize<Totals>($"{{\"Kills\":{i},\"PlayerSubteamId\":{i/3+1},\"PlayerAugment1\":12}}"))).ToArray();
        var result = Result.Create(new(1, 1750, "CHERRY", 600, rows), rows[0], "AP 350").NamedAugments(new Dictionary<int, string> { [12] = "Example" });
        Check(result.Sides.Length == 6 && result.Team.Count() == 3 && result.Me.Augments == "Example" && result.LiveStats == "AP 350", "Results");
        Check(result.Game.Participants.Count(p => p.Badge.StartsWith("MVP")) == 1 && result.Game.Participants.Select(p => p.Badge).Distinct().Count() == 18, "Ranking");
        var arenaPlayer = JsonSerializer.Deserialize<Participant>("""{"teamId":200,"playerSubteamId":3,"subteamPlacement":5}""",
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Check(arenaPlayer.Team == "Team 3 · #5" && (arenaPlayer with { PlayerSubteamId = 0, TeamId = 0 }).Team == "Unknown",
            "Profile shows Arena squad and placement, not Blue or Red");
        var incomplete = rows.Select((p, i) => i < 2 ? p with { Stats = p.Stats with { PlayerSubteamId = 0 } } : p).ToArray();
        var unknownTeam = Result.Create(result.Game with { Participants = incomplete }, incomplete[0]);
        Check(!unknownTeam.Team.Any() && !unknownTeam.Performance.Contains("participation") &&
            unknownTeam.Sides.Any(s => s.Label.Contains("unavailable") && s.Players.Length == 2) &&
            unknownTeam.Game.Participants.All(p => p.Badge == ""), "Arena without squads: no blue/red fallback, team KP or MVP");
        Console.WriteLine("Arena: squad and placement in profile; missing subteam IDs suppress inferred teams, KP and MVP.");
        Check(Benchmarks.Compare(result, [result], new() { [1] = new() { [1] = "GOLD", [2] = "GOLD" } })
            .Contains("Solo GOLD (n=1)"), "Tier benchmark excludes self");
        var partialSquad = Result.Create(result.Game with { Participants = incomplete }, incomplete[3]);
        Check(!partialSquad.Performance.Contains("participation"), "Unknown squads may change known team totals");
        var mirrored = result with { Game = result.Game with { Participants = [rows[0], rows[1], rows[2] with { ChampionId = 2 }] } };
        Check(!Benchmarks.Compare(mirrored, [mirrored], new() { [1] = new() { [1] = "GOLD", [2] = "GOLD" } })
            .Contains("Solo GOLD"), "Do not assign one loading rank to two post-game players");
        Console.WriteLine("Recap: incomplete Arena squads hide team shares; mirrored champions excluded from rank comparison.");
        using var stub = new RosterClient();
        using var http = new HttpClient(stub) { BaseAddress = new Uri("https://127.0.0.1:1234/") };
        var api = new LeagueClient(http);
        var history = new History(api);
        history.Refresh(default).GetAwaiter().GetResult();
        Check(history.PlayerStats(34, 440).Contains("70% magic") && history.PlayerStats(34, 420) == "", "Champion damage by queue");
        Check(history.Estimate([34], 440).Contains("Magic 70%") && history.DamageSplit(34, 440).Contains("70% magic"), "Complete damage samples");
        var mayhemItem = (history.Games[0].Me.Stats with { Item6 = 220013 }).Items.Single();
        Check(mayhemItem.Id == "220013" && mayhemItem.Name == "Poro-Snax" && mayhemItem.Portrait != null, "Mayhem Poro-Snax");
        Console.WriteLine("Mayhem inventory fixture: 220013 Poro-Snax sprite available.");
        Check(!history.Estimate([34, 103], 440).Contains('%') && !history.Estimate([34, 0], 440).Contains('%'), "No partial team damage");
        var sampleFeed = JsonNode.Parse(App.Read("demo.json"));
        sampleFeed["allPlayers"][2]["items"] = JsonNode.Parse("""[{"itemID":3865},{"itemID":3866},{"itemID":1208}]""");
        sampleFeed["allPlayers"][0]["items"] = JsonNode.Parse("""[{"itemID":3877}]""");
        var feed = Match.Parse(sampleFeed.ToJsonString());
        Check(feed.MyItems.SequenceEqual(new[] { 3865, 3866, 1208 }) && feed.Me.ChampionId == 103, "Only my live items");
        var own = history.Games[0].Me with { ChampionId = 103, Timeline = new("BOTTOM", "DUO_SUPPORT") };
        var support = Result.Create(history.Games[0].Game with { Participants = [own] }, own);
        history.Support.Observe(17, 103, feed);
        history.Support.Observe(18, 103, feed);
        history.Refresh(default, activeGame: 18).GetAwaiter().GetResult();
        history.Support.Observe(17, 103, feed with { Seconds = 1180 });
        var reportText = history.Support.Load(support, default).GetAwaiter().GetResult();
        Check(reportText.Contains("00:25   World Atlas   ·   League purchase") &&
            reportText.Contains("18:42   Runic Compass   ·   First seen live") && !reportText.Contains("Bloodsong") &&
            reportText.Contains("18:42   Support Quest Reward   ·   First seen live") &&
            !reportText.Contains("19:40") && !reportText.Contains("Dream Maker"), "Support timing precedence, side and duration");
        // Observations/support-lulu.txt: public final stats only, no item event timestamp.
        var lulu = new FinishedPlayer(5, 117, 100, JsonSerializer.Deserialize<Totals>(
            """{"Item0":3222,"Item1":2031,"Item2":3870,"Item3":3158,"Item4":3067,"VisionScore":62,"TotalHeal":2834,"WardsPlaced":27,"WardsKilled":6,"VisionWardsBoughtInGame":11}"""));
        var finalOnly = Result.Create(new(20, 420, "CLASSIC", 1255, [lulu]), lulu);
        var untimed = history.Support.Describe(finalOnly, []);
        Check(history.Support.Relevant(finalOnly) && untimed.Contains("Dream Maker") && untimed.Contains("time unavailable") &&
            untimed.Contains("Vision 62") && untimed.Contains("Wards placed 27   ·   Cleared 6   ·   Control wards bought 11") &&
            !reportText.Contains("Wards placed") && !untimed.Contains("00:00"), "Final support item must remain visible without a timeline");
        Console.WriteLine("Public Support sample (final stats only): " + untimed);
        var draft = (DraftPane)window.FindName("Draft");
        draft.History = history;
        window.Display(null);
        ((RadioButton)window.FindName("RecapTab")).IsChecked = true;
        ((RadioButton)window.FindName("Overview")).IsChecked = true;
        var recent = (ComboBox)window.FindName("Recent");
        var supportText = (TextBlock)window.FindName("SupportText");
        recent.ItemsSource = new[] { support with { Benchmark = "Offline support fixture · not a real match" }, history.Games[0] };
        recent.SelectedIndex = 0;
        render("support-fixture", 1104, 729);
        Check(supportText.Text == reportText && supportText.Visibility == System.Windows.Visibility.Visible, "Support report in Overview");
        recent.SelectedIndex = 1;
        Check(supportText.Text == "", "No stale report on non-Support match");
        draft.History = null;
        Console.WriteLine("WPF Support: report visible in Overview, cleared after selection change.");
        var old = support with { Game = support.Game with { GameId = 18 } };
        Check(history.Support.Describe(old, []).Contains("18:42"), "Pending game survives history refresh");
        history.Refresh(default).GetAwaiter().GetResult();
        Check(history.Support.Describe(old, [new("ITEM_PURCHASED", null, 1, 3865)]).Contains("No item timestamps"), "Missing time and game isolation");
        using var wrongClient = new RosterClient { WrongParticipant = true };
        using var wrongHttp = new HttpClient(wrongClient) { BaseAddress = http.BaseAddress };
        var inconsistent = new History(new LeagueClient(wrongHttp));
        inconsistent.Refresh(default).GetAwaiter().GetResult();
        Check(inconsistent.Games.Single().Game.Participants.Single().ChampionId == 34, "Reject mismatched history detail");
        Console.WriteLine("Mismatched match participant rejected; only the local summary retained.");
        var times = history.Support.Describe(old, [new("ITEM_PURCHASED", 0, 1, 3865), new("ITEM_TRANSFORMED", 268900, 1, 3866)]);
        Check(times.Contains("00:00   World Atlas") && times.Contains("04:28   Runic Compass   ·   League transformation"), "Explicit zero and item transformation");
        Console.WriteLine("Support fixture: " + reportText + "\nExplicit zero vs missing timestamp, transformation, pending result and eviction passed.");
        Console.WriteLine("Partial/unknown team coverage hidden, per-champion queue samples, missing support times and game isolation passed.");
        var delayed = new History(api);
        delayed.Snapshots[19] = "Last live sample · Armor 207";
        delayed.Refresh(default, 19).GetAwaiter().GetResult();
        Check(delayed.Games[0].Game.GameId == 19 && delayed.Games[0].Me.ChampionId == 103 &&
            delayed.Games[0].Game.Participants.Length == 2 && delayed.Games[0].LiveStats.Contains("207"), "Delayed list: missing direct post-game result");
        stub.ListUnavailable = true;
        var directOnly = new History(api);
        directOnly.Refresh(default, 19).GetAwaiter().GetResult();
        Check(directOnly.Games.Single().Me.ChampionId == 103 && directOnly.Games.Single().Game.Participants.Length == 2,
            "Verified result while list is unavailable");
        stub.ListUnavailable = false;
        Console.WriteLine("History list HTTP 503: verified full game detail still available.");
        stub.Unrelated = true;
        var unrelated = new History(api);
        unrelated.Refresh(default, 19).GetAwaiter().GetResult();
        Check(unrelated.Games.All(g => g.Game.GameId != 19), "Do not attribute another account's result");
        stub.Unrelated = false;
        Console.WriteLine("Delayed history: exact game ID and local participant recovered, last sample attached, unrelated account rejected.");
        var after = new MainWindow();
        var phase = typeof(MainWindow).GetMethod("PhaseChanged", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .CreateDelegate<Action<string, LeagueClient>>(after);
        var selection = (ComboBox)after.FindName("Recent");
        var tab = (RadioButton)after.FindName("RecapTab");
        phase("InProgress", api);
        var snapshot = (RadioButton)after.FindName("Snapshot");
        var recapView = (ScrollViewer)after.FindName("RecapView");
        stub.Unrelated = true;
        recapView.DataContext = new Recap(game with { GameId = 18 }, "", new());
        phase("WaitingForStats", api);
        Check(tab.IsChecked != true, "Unrelated snapshot must not open");
        recapView.DataContext = new Recap(game with { GameId = 19 }, "", new());
        var pending = typeof(MainWindow).GetMethod("ShowPendingSnapshot", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        pending.Invoke(after, null);
        Check(tab.IsChecked == true && snapshot.IsChecked == true && selection.Visibility == System.Windows.Visibility.Hidden,
            "Pending result should show matching snapshot without stale title");
        stub.Unrelated = false;
        phase("PreEndOfGame", api);
        Check(snapshot.IsChecked == false && selection.Visibility == System.Windows.Visibility.Visible, "Official result replaces snapshot");
        Console.WriteLine("WPF: ignored unrelated snapshot, opened matching Live snapshot, then switched to verified result.");
        Check(tab.IsChecked == true && selection.SelectedItem is Result { Game.GameId: 19 }, "Expected direct post-game selection");
        phase("PreEndOfGame", api);
        phase("EndOfGame", api);
        Check(selection.SelectedItem is Result { Game.GameId: 19 }, "Stale history replaced the just-finished match");
        selection.SelectedIndex = 1;
        phase("Lobby", api);
        Check(selection.SelectedItem is Result { Game.GameId: 17 }, "Lobby reset manual history selection");
        phase("ChampSelect", new LeagueClient(http));
        Check(recapView.DataContext == null && selection.SelectedItem == null &&
            ((ScrollViewer)after.FindName("Official")).DataContext == null, "Previous session results must not survive reconnect");
        Console.WriteLine("WPF: League session replacement clears the previous snapshot and official result.");
        after.Close();
        Console.WriteLine("WPF: late match list did not undo the direct result across WaitingForStats, PreEndOfGame and EndOfGame.");
        var party = Roster.PartyIds(api, default).GetAwaiter().GetResult();
        var roster = new Roster();
        roster.Load(api, party, default).GetAwaiter().GetResult();
        Check(roster.Details[34].Contains("DUO") && roster.Details[103].Contains("DUO") &&
            roster.Details[34].Contains("60% WR") && roster.Ranks[34] == "GOLD" && roster.Squads[103] == 3, "Verified party and rank");
        var unknown = new Roster();
        unknown.Load(api, [party[0], "not-in-roster"], default).GetAwaiter().GetResult();
        Check(unknown.Details.Values.All(s => !s.Contains("DUO") && !s.Contains("PREMADE")), "No speculative party label");
        stub.Practice = true;
        var practice = new Roster();
        practice.Load(api, [], default).GetAwaiter().GetResult();
        Check(practice.Teams.Single().Ids.SequenceEqual(new[] { 103 }) && practice.Details.Count == 0 &&
            practice.Ranks.Count == 0, "Practice ignores unrelated gameflow players");
        Console.WriteLine("Practice loading: only local selection, no opponent lookup.");
        stub.Practice = false;
        stub.Coop = true;
        var bots = new Roster();
        bots.Load(api, [], default).GetAwaiter().GetResult();
        Check(bots.Teams[0].Ids.Length == 2 && bots.Teams[1].Ids.Length == 0 &&
            bots.Teams[1].Label.Contains("Waiting for bot lineup"), "Waiting for bots absent from Gameflow");
        Console.WriteLine("Co-op loading: no bot lineup inferred from empty opposing side.");
        Check((result.Game with { QueueId = 890, GameMode = "SWIFTPLAY" }).Mode == "Co-op vs AI · Intermediate" &&
            (result.Game with { QueueId = 480, GameMode = "SWIFTPLAY" }).Mode == "Swiftplay", "Same game mode, different queues");
        Console.WriteLine("Gameflow queue 890 takes precedence over SWIFTPLAY; queue 480 remains Swiftplay.");
        var human = game.Me with { ChampionId = 34, IsBot = false };
        Check(bots.PlayerDetail(human).Contains("Mastery") && bots.PlayerDetail(human with { IsBot = true }) == "Bot",
            "Bot must not inherit mastery or rank from human on same champion");
        Console.WriteLine("Co-op: bot on mirrored champion does not inherit human mastery or rank.");
        var enrich = typeof(MainWindow).GetMethod("Enrich", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .CreateDelegate<Func<Match, Roster, Match>>(window);
        var mismatched = game with { Me = game.Me with { ChampionId = 34 } };
        Check(bots.Mine == 103 && ReferenceEquals(enrich(mismatched, bots), mismatched),
            "Do not assign game ID, guide or roster to wrong live champion");
        Console.WriteLine("Mismatched Live champion: no imported game ID, guide or roster details.");
        stub.Coop = false;
        stub.Split = true;
        var split = new Roster();
        split.Load(api, party, default).GetAwaiter().GetResult();
        Check(split.Details.Count == 2 && split.Details.Values.All(s => !s.Contains("DUO")), "Separate Arena squads");
        stub.Mirror = true;
        var mirror = new Roster();
        mirror.Load(api, party, default).GetAwaiter().GetResult();
        Check(!mirror.Details.ContainsKey(103) && !mirror.Ranks.ContainsKey(103) && !mirror.Squads.ContainsKey(103),
            "Anonymous mirror must not inherit another player's rank, mastery or squad");
        Console.WriteLine("Arena fixture: separate squads not DUO; anonymous mirror suppresses champion-keyed details, rank and squad.");
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var me = rows[0] with { Timeline = new("BOTTOM", "DUO_SUPPORT") };
            var ranked = new Result(new FinishedGame(15, 420, "CLASSIC", 1200, [me]) { GameCreation = 1730000000000 }, me);
            var change = new LpNotice(15, "RANKED_SOLO_5x5", 20);
            LpHistory Update(params LpNotice[] notices) => LpHistory.Merge(folder, "test-user", [ranked], notices);
            Check(Update(change with { GameId = 16 }, change with { QueueType = "RANKED_FLEX_SR" },
                change with { LeaguePointsDelta = null }).Entries.Length == 0, "Reject unmatched LP");
            Check(Update(change, change with { LeaguePointsDelta = 19 }).Entries.Length == 0, "Conflicting LP");
            var early = ranked with { Me = me with { Timeline = null } };
            var initial = LpHistory.Merge(folder, "test-user", [early], [change, change]);
            Check(initial.Entries.Single().Role == "Unknown role", "Do not guess an early LP role");
            var different = ranked with { Me = me with { ChampionId = 999 } };
            Check(LpHistory.Merge(folder, "test-user", [different], []).Entries.Single().Role == "Unknown role",
                "Mismatched champion must not fill a missing role");
            Update();
            var lp = LpHistory.Merge(folder, "test-user", [], []);
            Check(lp.Entries.Single() is { Role: "Support", Delta: 20 }, "Persist late role without another LP notification");
            Console.WriteLine("LP: late Support role persisted without repeating notice; mismatched champion ignored, +20 unchanged.");
            Check(lp.Entries.Single().Role == "Support" && lp.Totals.Contains("+20 LP") && Update(change).Entries.Length == 1, "Deduplicate LP");
            Check(Update().Entries.Single().Line.Contains("+20 LP"), "Reload LP");
            Check(LpHistory.Merge(folder, "other-user", [ranked], []).Entries.Length == 0, "Account isolation");
            var stored = Directory.GetFiles(folder, "lp-*.json").Single();
            LocalProfile.RecordLp(api, 17, folder, default).GetAwaiter().GetResult();
            var profile = LocalProfile.Load(api, default, folder).GetAwaiter().GetResult();
            Check(profile.Lp.Entries.Single().Line.Contains("-14 LP") && profile.Lp.Totals.Contains("Mid"), "End of game LP read");
            ((RadioButton)window.FindName("ProfileTab")).IsChecked = true;
            var pane = (ProfilePane)window.FindName("LookupPane");
            var report = (ScrollViewer)pane.FindName("Report");
            report.DataContext = profile with { RiotId = "LP test fixture" };
            report.Visibility = System.Windows.Visibility.Visible;
            ((TextBox)pane.FindName("PlayerId")).Clear();
            window.Display(null);
            ((TextBlock)pane.FindName("Feedback")).Text = "Offline fixture · not a real match";
            var expander = (Expander)pane.FindName("LpDetails");
            expander.IsExpanded = true;
            render("lp-fixture", 1104, 729);
            Check(expander.Header.ToString().Contains("1 recorded"), "Profile LP binding");
            stub.SwitchAccount = true;
            try { LocalProfile.Load(api, default, folder).GetAwaiter().GetResult(); throw new Exception("Account changed"); }
            catch (JsonException) { }
            Check(Directory.GetFiles(folder, "lp-*.json").Length == 2, "No LP write after account switch");
            Check(!File.ReadAllText(stored).Contains("test-user"), "No account name in LP file");
            File.WriteAllText(stored, "{broken");
            try { Update(change); throw new Exception("Invalid LP history accepted"); } catch (JsonException) { }
            Check(File.ReadAllText(stored) == "{broken", "Preserve invalid LP history");
            Console.WriteLine("LP fixtures: verified game/queue, role, conflicts, persistence, account isolation and corrupt file passed.");
            var detailsPane = (ScrollViewer)pane.FindName("Details");
            detailsPane.Visibility = System.Windows.Visibility.Visible;
            pane.PrepareLookup("Other#TAG");
            Check(detailsPane.Visibility == System.Windows.Visibility.Collapsed, "Search hides an open match detail");
            var file = Path.Combine(folder, "settings.json");
            var saved = new MainWindow(file);
            Check(!new Preferences().FocusOnLock, "Existing default is focus on draft");
            ((CheckBox)saved.FindName("FocusOnLock")).IsChecked = true;
            ((CheckBox)saved.FindName("SpellSetting")).IsChecked = true;
            ((ComboBox)saved.FindName("FlashSlot")).SelectedIndex = 2;
            ((ComboBox)saved.FindName("BuildStrategy")).SelectedIndex = 3;
            ((CheckBox)saved.FindName("CardStats")).IsChecked = false;
            var prefs = Preferences.Load(file);
            Check(prefs.FocusOnLock && prefs.Spells && prefs.Build == 3 && prefs.Flash == 2 && !prefs.CardStats && !prefs.Runes, "Preference save");
            var restored = new MainWindow(file);
            Check(((CheckBox)restored.FindName("SpellSetting")).IsChecked == true &&
                ((ComboBox)restored.FindName("FlashSlot")).SelectedIndex == 2, "Preference restore");
            saved.Close();
            restored.Close();
            var plan = new ClassicPlan();
            var item = new ListingRow("Fury", "", null, 512, 4);
            plan.Change(item, 1);
            var preset = Path.Combine(folder, "preset.json");
            plan.Save(preset);
            Check(ClassicPlan.Load(preset, [item]).Summary == plan.Summary, "Classic preset");
            try { ClassicPlan.Load(preset, []); throw new Exception("Stale preset accepted"); }
            catch (JsonException) { }
        }
        finally { Directory.Delete(folder, true); }
        Console.WriteLine("Queue guides, Arena, verified DUO, MVP, augment names, benchmarks, settings and Classic presets passed.");
    }

    sealed class RosterClient : HttpMessageHandler
    {
        LpNotice[] Notifications()
        {
            SwitchAccount = false;
            return [];
        }

        static object RankedGame(int champion = 34) => new
        {
            gameId = 17, queueId = 440, gameDuration = 1560, gameCreation = 1731000000000L, gameMode = "CLASSIC",
            participants = new[] { new { participantId = 1, championId = champion, timeline = new { lane = "MIDDLE", role = "SOLO" },
                stats = new { win = false, kills = 2, assists = 6, deaths = 4, goldEarned = 8500, totalMinionsKilled = 160, totalDamageDealtToChampions = 10000,
                    physicalDamageDealtToChampions = 2000, magicDamageDealtToChampions = 7000, trueDamageDealtToChampions = 1000 } } }
        };

        public bool SwitchAccount, WrongParticipant, Unrelated, Split, Mirror, Practice, Coop, ListUnavailable;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Check(request.Method == HttpMethod.Get, "Unexpected write");
            var members = new[] { new { puuid = "test-account-0001", championId = 103, subteamId = 3 },
                new { puuid = "test-account-0002", championId = 34, subteamId = Split ? 4 : 3 } };
            if (ListUnavailable && request.RequestUri.AbsolutePath.EndsWith("/current-summoner/matches"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            if (Mirror) members = [.. members, new { puuid = "", championId = 103, subteamId = 5 }];
            object value = request.RequestUri.AbsolutePath switch
            {
                "/lol-lobby/v2/lobby" => new { partyId = "party", members, localMember = members[0] },
                "/lol-gameflow/v1/gameflow-phase" => "InProgress",
                "/lol-gameflow/v1/session" => new { gameData = new { gameId = 19, queue = new { id = Practice ? 3140 : Coop ? 890 : 1750 },
                    teamOne = members, playerChampionSelections = members } },
                "/lol-summoner/v1/current-summoner" => SwitchAccount ? members[1] : members[0],
                "/lol-ranked/v1/current-lp-change-notification" => new LpNotice(17, "RANKED_FLEX_SR", -14),
                "/lol-ranked/v1/notifications" => Notifications(),
                "/lol-match-history/v1/products/lol/current-summoner/matches" => new { games = new { games = new[] { RankedGame(), RankedGame() } } },
                "/lol-match-history/v1/games/17" => RankedGame(WrongParticipant ? 103 : 34),
                "/lol-match-history/v1/games/19" => new { gameId = 19, queueId = 1750, gameDuration = 1100, gameMode = "CHERRY",
                    participantIdentities = new[] { new { participantId = 2, player = Unrelated ? members[1] : members[0] } },
                    participants = new[] { new { participantId = 1, championId = 34, stats = new { win = false } },
                        new { participantId = 2, championId = 103, stats = new { win = true } } } },
                "/lol-match-history/v1/game-timelines/17" => new { frames = new[] { new { events = new SupportReport.ItemEvent[] {
                    new("ITEM_PURCHASED", 25000, 1, 3865), new("ITEM_PURCHASED", 26000, 2, 3877),
                    new("ITEM_PURCHASED", 1800000, 1, 3870), new("ITEM_DESTROYED", 80000, 1, 3877) } } } },
                string path when path.Contains("champion-mastery") => new[] { new { championId = 34, championLevel = 7 } },
                string path when path.Contains("ranked-stats") => new { queues = new[] { new { queueType = "RANKED_SOLO_5x5",
                    tier = "GOLD", division = "II", wins = 6, losses = 4 } } },
                _ => throw new InvalidOperationException("Unexpected roster read")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(value) });
        }
    }
}
