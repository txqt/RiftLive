using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RiftLive;

class Program
{
    static void Check(bool condition)
    {
        if (!condition) throw new Exception("Check failed.");
    }

    [STAThread]
    static void Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        try { Run(args); }
        catch (IOException ex) when (LeagueClient.CorruptStorage(ex))
        {
            Console.Error.WriteLine(LeagueClient.StorageWarning);
            Environment.ExitCode = 1;
        }
    }

    static void Run(string[] args)
    {
        var app = new App();
        if (args.Contains("--ocr-layout"))
        {
            foreach (var path in args.Skip(Array.IndexOf(args, "--ocr-layout") + 1))
            {
                var source = BitmapDecoder.Create(new Uri(Path.GetFullPath(path)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                var frame = new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0);
                BitmapSource Band(double y, double h) => new CroppedBitmap(frame, new Int32Rect(0,
                    (int)(frame.PixelHeight * y), frame.PixelWidth, (int)(frame.PixelHeight * h)));
                var titles = Band(AugmentReader.BandTop, AugmentReader.BandHeight);
                var layout = OfferLayout.Detect(titles, Band(OfferLayout.ButtonTop, OfferLayout.ButtonHeight), frame.PixelHeight);
                var timer = System.Diagnostics.Stopwatch.StartNew();
                var labels = layout == null ? [] : AugmentReader.ReadTitles(titles, layout.Titles, 1, default).GetAwaiter().GetResult();
                Console.WriteLine($"{Path.GetFileName(path)}: slots={layout?.Titles.Length ?? 0} buttons={layout?.Buttons} muted={layout?.Muted} frames={layout?.Frames} ids={string.Join(',', labels.Select(c => c.Augment.Id))} time={timer.ElapsedMilliseconds}ms");
            }
            return;
        }
        if (args.Contains("--ocr-file"))
        {
            var path = args[Array.IndexOf(args, "--ocr-file") + 1];
            var decoder = new System.Windows.Media.Imaging.PngBitmapDecoder(new Uri(Path.GetFullPath(path)),
                BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var image = decoder.Frames[0];
            var lines = AugmentReader.Lines(image, 1, default).GetAwaiter().GetResult();
            foreach (var line in lines.OrderBy(l => l.Bounds.Y))
            {
                var (best, distance) = AugmentReader.Nearest(line.Text);
                Console.WriteLine($"{line.Bounds.X,4:0},{line.Bounds.Y,4:0} {line.Bounds.Width,4:0}x{line.Bounds.Height,2:0}  {line.Text}   [nearest {best?.Name} d={distance}]".TrimEnd());
            }
            foreach (var card in AugmentReader.Recognize(image, 1, default).GetAwaiter().GetResult())
                Console.WriteLine($"CARD {card.Augment.Name} / {card.Augment.Vietnamese} at {card.Bounds.X:0},{card.Bounds.Y:0}");
            return;
        }
        if (args.Contains("--reader-offline"))
        {
            // Isolate the failure to this test process, before the public client is used.
            using var offline = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            offline.Start();
            HttpClient.DefaultProxy = new WebProxy("http://" + offline.LocalEndpoint);
            var reader = new ExplorePane();
            var lines = (ListBox)reader.FindName("Lines");
            var body = (StackPanel)reader.FindName("ArticleBody");
            lines.ItemsSource = new[] { new ListingRow("New Dawn", "", "new-dawn") };
            lines.SelectedIndex = 0;
            var test = app.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    ((Button)reader.FindName("Read")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    using var connection = await offline.AcceptTcpClientAsync(deadline.Token);
                    offline.Stop();
                    connection.Close();
                    while (!body.Children.OfType<TextBlock>().Any(t => t.Text.Contains("Article unavailable")))
                        await Task.Delay(25, deadline.Token);
                    Check(body.Children.Count == 1);
                    ((Button)reader.FindName("BackButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(body.Children.Count == 0 && lines.SelectedIndex == 0 && ((DockPanel)reader.FindName("Browser")).Visibility == Visibility.Visible);
                    Console.WriteLine("WPF reader: simulated HTTP failure on New Dawn, loading replaced by error, back kept selection. No system network changes.");
                }
                finally { app.Shutdown(); }
            });
            app.Run();
            test.Task.Unwrap().GetAwaiter().GetResult();
            return;
        }
        if (args.Contains("--browse"))
        {
            foreach (var section in Meta.Sections.Keys)
            {
                try
                {
                    var lines = Meta.Browse(section, default).GetAwaiter().GetResult();
                    Console.WriteLine($"{section}: {lines.Length}");
                    Check(lines.Length > 0);
                    if (section == "Classic · Masteries")
                    {
                        var dependencies = lines.Where(r => r.Requires != 0).ToArray();
                        Check(dependencies.Length > 0 && dependencies.All(row => lines.Any(p => p.MasteryId == row.Requires)));
                        Console.WriteLine($"Classic: {dependencies.Length} valid prerequisite links");
                    }
                }
                catch (Exception ex) { Console.WriteLine(section + ": " + ex.Message); Environment.ExitCode = 1; }
            }
            return;
        }
        if (args.Contains("--competitive"))
        {
            var matches = Meta.Pro(34, default).GetAwaiter().GetResult();
            Check(matches.Any(p => p.Played != null && p.Region != "" && p.Opponent > 0));
            Console.WriteLine($"Pro Ranked: {matches.Length}, region and timestamp {matches.Count(p => p.Played != null && p.Region != "")}");
            var masters = Meta.Masters(34, "mid", default).GetAwaiter().GetResult();
            Check(masters.Build.Items.Length > 0 && masters.Perks.Length == 9);
            Console.WriteLine($"Master+ {masters.Source}: {masters.Rows.Length} rows");
            foreach (var mode in new[] { "ranked", "aram", "aram-mayhem" })
            {
                var styleGuide = Meta.Get(34, mode, "mid", default).GetAwaiter().GetResult();
                var styles = Meta.Styles(styleGuide, default).GetAwaiter().GetResult();
                Console.WriteLine($"{mode} · exact queue, patch and position: {styles.Length} styles");
                Check(styles.All(s => s.Patch == styleGuide.Patch && s.Rows.Any(r => r.Kind == "Skills") && s.Rows.Any(r => r.Spells.Length == 2)));
                if (mode == "ranked") Check(styles.Length > 0);
            }
            var team = Meta.TeamGuides(masters, default).GetAwaiter().GetResult();
            Console.WriteLine($"Team: {team.Checked} pro pages checked · {team.Builds.Length} verified lineups · {team.Pairs.Length} Master+ pairs");
            Check(team.For([]).Length == 0);
            foreach (var sample in team.Builds)
                Check(team.For(sample.Allies).Any(p => p.Items.Length > 0 && p.Stats.Contains("Played with")));
            var tournaments = Meta.Tournaments(34, default).GetAwaiter().GetResult();
            Check(tournaments.Any(p => p.Opponent > 0 && p.Items.Length > 0));
            Console.WriteLine($"Tournament games: {tournaments.Length}");
            var otps = Meta.OneTricks(34, "mid", "VN2", default).GetAwaiter().GetResult();
            Console.WriteLine($"Verified OTP (VN2, mid): {otps.Length}");
            Check(otps.All(p => p.Region == "VN2" && p.Position == "mid" && p.Opponent > 0));
            var live = Meta.LivePros("KR", default).GetAwaiter().GetResult();
            Console.WriteLine($"Live KR: {live.Length}");
            return;
        }
        if (args.Contains("--meta"))
        {
            foreach (var mode in new[] { "aram-mayhem", "aram", "ranked", "classic", "arena", "aram-mayhem-classic", "urf" })
            {
                var tier = Meta.Tiers(mode, default).GetAwaiter().GetResult();
                var advice = Meta.Get(34, mode, "mid", default).GetAwaiter().GetResult();
                Console.WriteLine($"{advice.Source} · {tier.Length} tiers from {tier[0].Provider} · {advice.Runes} · {advice.Augments.Length} augments");
                if (mode == "aram-mayhem")
                {
                    var ranks = Meta.Tiers(mode, default, preferOpgg: true).GetAwaiter().GetResult();
                    Check(ranks.Any(t => t.Id == 34) && advice.Provider == "OP.GG" && advice.Build.Items.Length > 0);
                    Console.WriteLine($"Dedicated Mayhem guide · {ranks.Length} tiers from {ranks[0].Provider}");
                }
                foreach (var row in advice.Rows.DistinctBy(x => x.Kind)) Console.WriteLine($"{row.Kind}: {row.Description} {row.Stats}");
                Check(tier.Any(t => t.Id == 34) && advice.Rows.Any(r => r.Kind == "Skills"));
                if (mode is "aram-mayhem" or "aram" or "ranked") Check(advice.Build.Items.Length > 0);
            }
            var pro = Meta.Pro(34, default).GetAwaiter().GetResult();
            Check(pro.Any(p => p.Opponent > 0 && p.Position != "" && p.Patch != ""));
            Console.WriteLine($"Pro builds: {pro.Length}");
            foreach (var queue in new[] { 2400, 1750 })
            {
                var names = Meta.AugmentNames(queue, default).GetAwaiter().GetResult();
                Check(names.Count > 0);
                Console.WriteLine($"Augment names {queue}: {names.Count}");
            }
            foreach (var topic in new[] { "Synergies", "Counters", "One tricks" })
                Console.WriteLine($"{topic}: {Meta.ChampionStats(topic, 34, "mid", default).GetAwaiter().GetResult().Length}");
            Console.WriteLine($"VN ladder: {Meta.Ladder(default).GetAwaiter().GetResult().Length}");
            return;
        }
        if (args.Contains("--bot-guide"))
        {
            using var cert = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(App.Read("riotgames.pem"));
            using var session = LeagueClient.Connect(cert);
            var league = new LeagueClient(session);
            var roster = new Roster();
            roster.Load(league, [], default).GetAwaiter().GetResult();
            if (!Queues.BotRift(roster.QueueId) || roster.Mine <= 0) { Console.WriteLine("No active Co-op game."); return; }
            var guideData = Meta.Get(roster.Mine, "ranked", "", default).GetAwaiter().GetResult() with { Queue = roster.QueueId };
            Check(!guideData.AutoEligible && guideData.CanImport);
            Console.WriteLine($"{DateTimeOffset.Now:O} Champion {guideData.Id}, {guideData.Source}");
            Console.WriteLine("Recommended items: " + string.Join(",", guideData.Build.Items));
            Console.WriteLine("Recommended perks: " + string.Join(",", guideData.Perks));
            Console.WriteLine("Recommended spells (not applied automatically): " + string.Join(",", guideData.Spells));
            return;
        }
        if (args.Contains("--compare-pages"))
        {
            using var cert = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(App.Read("riotgames.pem"));
            using var session = LeagueClient.Connect(cert);
            var league = new LeagueClient(session);
            Dictionary<long, string> Pages()
            {
                using var pages = JsonDocument.Parse(session.GetStringAsync("lol-perks/v1/pages").GetAwaiter().GetResult());
                return pages.RootElement.EnumerateArray().Where(p => p.GetProperty("isEditable").GetBoolean())
                    .ToDictionary(p => p.GetProperty("id").GetInt64(), p => string.Join("|", new[] { "name", "primaryStyleId", "subStyleId", "selectedPerkIds" }
                        .Select(key => p.GetProperty(key).GetRawText())));
            }
            var before = Pages();
            Console.WriteLine($"{DateTimeOffset.Now:O} Editable pages before: {before.Count}. No names or IDs recorded.");
            var until = DateTime.UtcNow.AddMinutes(17);
            while (DateTime.UtcNow < until)
            {
                var phase = league.Phase(default).GetAwaiter().GetResult();
                if (phase == "InProgress")
                {
                    var after = Pages();
                    int unchanged = before.Count(p => after.GetValueOrDefault(p.Key) == p.Value);
                    Console.WriteLine($"{DateTimeOffset.Now:O} InProgress: {unchanged}/{before.Count} existing pages unchanged (name, styles and perk IDs); {after.Keys.Except(before.Keys).Count()} new editable pages.");
                    return;
                }
                Thread.Sleep(3000);
            }
            return;
        }
        if (args.Contains("--live-only-end"))
        {
            using var cert = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(App.Read("riotgames.pem"));
            using var live = LeagueClient.LocalHttp(cert);
            live.Timeout = TimeSpan.FromSeconds(3);
            var tracking = new MatchTracker();
            int lastMinute = -1;
            var deadline = DateTime.UtcNow.AddMinutes(50);
            while (DateTime.UtcNow < deadline)
            {
                Match sample = null;
                try
                {
                    var body = live.GetStringAsync("https://127.0.0.1:2999/liveclientdata/allgamedata").GetAwaiter().GetResult();
                    sample = Match.Parse(body);
                    if (sample.Me?.ChampionId != 523 || sample.Mode != "SWIFTPLAY") return;
                    if (sample.Seconds / 60 != lastMinute)
                    {
                        lastMinute = sample.Seconds / 60;
                        Console.WriteLine($"{DateTimeOffset.Now:O} Aphelios {sample.Clock} · {sample.Me.Stats.Line} · CS {sample.Me.Stats.CreepScore} · KP {sample.Participation}");
                    }
                    using var rawEvents = JsonDocument.Parse(body);
                    if (rawEvents.RootElement.GetProperty("events").GetProperty("Events").EnumerateArray().Any(e => e.GetProperty("EventName").GetString() == "GameEnd"))
                    {
                        Console.WriteLine($"{DateTimeOffset.Now:O} Live Client GameEnd · {sample.Clock} · {sample.Me.Stats.Line} · CS {sample.Me.Stats.CreepScore}");
                        return;
                    }
                }
                catch (Exception ex) when (Failure.Missing(ex)) { }
                if (tracking.Observe(sample) is Recap observedEnd)
                {
                    Console.WriteLine($"{DateTimeOffset.Now:O} Feed lost, not an official result · {observedEnd.Last.Clock} · {observedEnd.Last.Me.Stats.Line} · CS {observedEnd.Last.Me.Stats.CreepScore} · {observedEnd.Summary}");
                    return;
                }
                Thread.Sleep(1000);
            }
            return;
        }
        if (args.Contains("--watch-bots"))
        {
            using var cert = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(App.Read("riotgames.pem"));
            using var session = LeagueClient.Connect(cert);
            var league = new LeagueClient(session);
            string previous = "";
            var until = DateTime.UtcNow.AddMinutes(20);
            while (DateTime.UtcNow < until)
            {
                try
                {
                    var state = league.Phase(default).GetAwaiter().GetResult();
                    var line = state;
                    if (state == "ReadyCheck") line += " · " + league.GetReady(default).GetAwaiter().GetResult().PlayerResponse;
                    if (state == "ChampSelect")
                    {
                        var frame = league.Session(default).GetAwaiter().GetResult();
                        line += $" · queue {frame.QueueId} · champion {frame.Me?.ChampionId} locked {frame.Locked} spells {frame.Me?.Spell1Id}/{frame.Me?.Spell2Id}";
                        if (Queues.BotRift(frame.QueueId) && frame.Locked)
                        {
                            using var page = JsonDocument.Parse(session.GetStringAsync("lol-perks/v1/currentpage").GetAwaiter().GetResult());
                            var rootPage = page.RootElement;
                            line += " · Rift Live rune page: " + (rootPage.GetProperty("name").GetString()?.StartsWith("Rift Live · ") == true);
                            line += " · perks " + string.Join(",", rootPage.GetProperty("selectedPerkIds").EnumerateArray().Select(x => x.GetInt32()));
                        }
                    }
                    if (line != previous) Console.WriteLine($"{DateTimeOffset.Now:O} {line}");
                    previous = line;
                    if (state == "InProgress") return;
                }
                catch (Exception ex) when (Failure.Missing(ex) || ex is KeyNotFoundException)
                {
                    if (previous != "missing") Console.WriteLine($"{DateTimeOffset.Now:O} Read unavailable: {ex.GetType().Name}");
                    previous = "missing";
                }
                Thread.Sleep(700);
            }
            return;
        }
        if (args.Contains("--practice-end") || args.Contains("--bot-end"))
        {
            using var cert = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(App.Read("riotgames.pem"));
            using var session = LeagueClient.Connect(cert);
            var league = new LeagueClient(session);
            var roster = new Roster();
            roster.Load(league, [], default).GetAwaiter().GetResult();
            bool bots = args.Contains("--bot-end");
            Check((bots ? Queues.BotRift(roster.QueueId) : roster.QueueId == 3140) && roster.GameId > 0 && roster.Mine > 0);
            Console.WriteLine($"Queue {roster.QueueId} · champion {roster.Mine} · loading picks {roster.Teams.Sum(t => t.Ids.Length)}");
            if (bots && RiotSettings.LeagueFolder() is string folder && Loadout.Champions.TryGetValue(roster.Mine, out var entry))
            {
                var recommended = Path.Combine(folder, "Config", "Champions", entry.Id, "Recommended");
                if (Directory.Exists(recommended))
                    foreach (var path in Directory.EnumerateFiles(recommended, "RiftLive-*.json"))
                    {
                        var bytes = File.ReadAllBytes(path);
                        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))[..24];
                        if (Path.GetFileName(path) != $"RiftLive-{digest}.json") continue;
                        using var set = JsonDocument.Parse(bytes);
                        if (set.RootElement.GetProperty("associatedChampions").EnumerateArray().Single().GetInt32() != roster.Mine) continue;
                        var ids = set.RootElement.GetProperty("blocks")[0].GetProperty("items").EnumerateArray().Select(i => int.Parse(i.GetProperty("id").GetString()));
                        Console.WriteLine($"Manual set, hash and champion match · {File.GetLastWriteTimeUtc(path):O} · items {string.Join(",", ids)} · shop visibility not verified");
                    }
            }
            using var live = LeagueClient.LocalHttp(cert);
            live.Timeout = TimeSpan.FromSeconds(3);
            var tracking = new MatchTracker();
            var history = new History(league);
            var deadline = DateTime.UtcNow.AddMinutes(bots ? 65 : 20);
            string previous = "";
            bool ended = false, trackingStart = true;
            Recap last = null;
            while (DateTime.UtcNow < deadline)
            {
                string phase;
                try { phase = league.Phase(default).GetAwaiter().GetResult(); }
                catch (Exception ex) when (Failure.Missing(ex)) { phase = "Unavailable"; }
                if (phase != previous) Console.WriteLine($"{DateTimeOffset.Now:O} League phase: {phase}");
                previous = phase;
                if (phase is not ("InProgress" or "Unavailable") && !ended)
                {
                    ended = true;
                    deadline = DateTime.UtcNow.AddSeconds(35);
                }
                if (ended && phase is "InProgress" or "ChampSelect" or "ReadyCheck") break;
                Match sample = null;
                try
                {
                    var body = live.GetStringAsync("https://127.0.0.1:2999/liveclientdata/allgamedata").GetAwaiter().GetResult();
                    sample = Match.Parse(body) with { GameId = roster.GameId };
                    Check((bots || sample.Mode == "PRACTICETOOL") && sample.Me?.ChampionId == roster.Mine);
                    if (trackingStart && bots)
                    {
                        using var rawFeed = JsonDocument.Parse(body);
                        var self = rawFeed.RootElement.GetProperty("activePlayer");
                        var mine = rawFeed.RootElement.GetProperty("allPlayers").EnumerateArray().Single(p => p.TryGetProperty("riotId", out var id) && id.GetString() == self.GetProperty("riotId").GetString());
                        Console.WriteLine("Live spells: " + string.Join(",", mine.GetProperty("summonerSpells").EnumerateObject().Select(p => p.Value.GetProperty("rawDisplayName").GetString())));
                        var perks = self.GetProperty("fullRunes");
                        Console.WriteLine("Live perks: " + string.Join(",", new[] { "generalRunes", "statRunes" }.SelectMany(k => perks.GetProperty(k).EnumerateArray()).Select(p => p.GetProperty("id").GetInt32())));
                    }
                    if (last != null || trackingStart) Console.WriteLine($"{sample.Clock} · {sample.Me.Champion} · {sample.Me.Stats.Line} · CS {sample.Me.Stats.CreepScore}");
                    trackingStart = false;
                    last = null;
                }
                catch (Exception ex) when (Failure.Missing(ex)) { }
                if (tracking.Observe(sample) is Recap practiceRecap)
                {
                    last = practiceRecap;
                    Console.WriteLine($"{DateTimeOffset.Now:O} Last sample: {last.Last.Clock} · {last.Last.Me.Stats.Line} · CS {last.Last.Me.Stats.CreepScore} · {last.Summary}");
                }
                if (ended && last != null)
                {
                    try
                    {
                        history.Refresh(default, roster.GameId).GetAwaiter().GetResult();
                        var result = history.Games.FirstOrDefault(r => r.Game.GameId == roster.GameId);
                        if (result != null)
                        {
                            Check(result.Me.ChampionId == roster.Mine && result.Game.QueueId == roster.QueueId);
                            Console.WriteLine($"Official match ID and champion verified: {result.Title} · {result.Me.Summary}");
                            return;
                        }
                    }
                    catch (Exception ex) when (Failure.Missing(ex)) { Console.WriteLine("History temporarily unavailable."); }
                }
                Thread.Sleep(ended ? 3000 : 1000);
            }
            Console.WriteLine($"{DateTimeOffset.Now:O} Observation ended. Phase changed: {ended}. Snapshot: {last != null}. No verified official result observed.");
            return;
        }
        if (args.Contains("--augment-probe"))
        {
            using var cert = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(App.Read("riotgames.pem"));
            using var live = LeagueClient.LocalHttp(cert);
            live.Timeout = TimeSpan.FromSeconds(5);
            using var stop = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
            async Task Probe()
            {
                Console.WriteLine($"{DateTimeOffset.Now:O} Augment probe: reading the local Live Client API until Ctrl+C. Play a Mayhem or Arena game and watch the augment choice.");
                var last = new Dictionary<string, string>();
                int failures = 0;
                while (!stop.IsCancellationRequested)
                {
                    try
                    {
                        using var response = await live.GetAsync("https://127.0.0.1:2999/liveclientdata/allgamedata", stop.Token);
                        if (response.StatusCode == HttpStatusCode.NotFound)
                        {
                            if (failures++ % 10 == 0) Console.WriteLine($"{DateTimeOffset.Now:O} No live game yet (HTTP 404). Waiting.");
                            await Task.Delay(2000, stop.Token);
                            continue;
                        }
                        response.EnsureSuccessStatusCode();
                        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(stop.Token));
                        failures = 0;
                        var now = new Dictionary<string, string>();
                        void Walk(JsonElement element, string path)
                        {
                            if (element.ValueKind == JsonValueKind.Object)
                                foreach (var property in element.EnumerateObject())
                                    Walk(property.Value, path == "" ? property.Name : path + "." + property.Name);
                            else if (element.ValueKind == JsonValueKind.Array)
                            {
                                int index = 0;
                                foreach (var item in element.EnumerateArray()) Walk(item, $"{path}[{index++}]");
                            }
                            else if (path.Contains("augment", StringComparison.OrdinalIgnoreCase))
                                now[path] = element.ToString();
                        }
                        Walk(doc.RootElement, "");
                        var root = doc.RootElement;
                        string Context()
                        {
                            var active = root.TryGetProperty("activePlayer", out var player) ? player : default;
                            var game = root.TryGetProperty("gameData", out var data) ? data : default;
                            var time = game.ValueKind == JsonValueKind.Object && game.TryGetProperty("gameTime", out var t) ? t.GetDouble() : 0;
                            var level = active.ValueKind == JsonValueKind.Object && active.TryGetProperty("level", out var l) ? l.GetInt32() : 0;
                            var gold = active.ValueKind == JsonValueKind.Object && active.TryGetProperty("currentGold", out var g) ? g.GetDouble() : 0;
                            return $"t={(int)time}s level={level} gold={(int)gold}";
                        }
                        foreach (var (key, value) in now)
                            if (!last.TryGetValue(key, out var old) || old != value)
                                Console.WriteLine($"{DateTimeOffset.Now:O} {Context()} {key} = {value}  (before: {old ?? "none"})");
                        foreach (var key in last.Keys.Except(now.Keys))
                            Console.WriteLine($"{DateTimeOffset.Now:O} {Context()} {key} disappeared");
                        last = now;
                    }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
                    catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException)
                    {
                        Console.WriteLine($"{DateTimeOffset.Now:O} Live read failed: {ex.Message}");
                    }
                    await Task.Delay(1000, stop.Token);
                }
                Console.WriteLine($"{DateTimeOffset.Now:O} Augment probe stopped. Last augment fields: {string.Join(", ", last.Keys)}");
            }
            try { Probe().GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
            return;
        }
        if (args.Contains("--live-read"))
        {
            using var cert = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(App.Read("riotgames.pem"));
            using var session = LeagueClient.Connect(cert);
            var league = new LeagueClient(session);
            var phase = league.Phase(default).GetAwaiter().GetResult();
            Console.WriteLine($"{DateTimeOffset.Now:O} League: {phase}");
            if (phase != "InProgress") return;
            var roster = new Roster();
            roster.Load(league, [], default).GetAwaiter().GetResult();
            using var live = LeagueClient.LocalHttp(cert);
            live.Timeout = TimeSpan.FromSeconds(12);
            Console.WriteLine($"Gameflow: queue {roster.QueueId}, {roster.Teams.Sum(t => t.Ids.Length)} picks, {roster.Details.Values.Count(s => s.Contains("Mastery"))} mastery entries.");
            using var response = live.GetAsync("https://127.0.0.1:2999/liveclientdata/allgamedata").GetAwaiter().GetResult();
            if (response.StatusCode == HttpStatusCode.NotFound) { Console.WriteLine("Live Client HTTP 404 · no live sample"); return; }
            response.EnsureSuccessStatusCode();
            var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            var observed = Match.Parse(body, roster.Squads);
            Check(roster.GameId > 0 && observed.Me != null && observed.Teams.Length >= 2);
            Console.WriteLine($"Queue {roster.QueueId} · {observed.Map} · {observed.Mode} · {observed.Clock} · {observed.Me.Champion} · KDA {observed.Me.Stats.Line} · CS {observed.Me.Stats.CreepScore}");
            Console.WriteLine($"Team KP: {observed.KillSummary} · {observed.Participation} · {observed.Me.Pace} CS/min · {observed.Gold} gold · {observed.Defenses}");
            Console.WriteLine("Inventory IDs: " + string.Join(", ", observed.MyItems));
            using var raw = JsonDocument.Parse(body);
            var active = raw.RootElement.GetProperty("activePlayer");
            if (active.TryGetProperty("riotId", out var localId) && !string.IsNullOrEmpty(localId.GetString()))
            {
                var mine = raw.RootElement.GetProperty("allPlayers").EnumerateArray().Single(p =>
                    p.TryGetProperty("riotId", out var id) && id.GetString() == localId.GetString());
                var inventory = mine.GetProperty("items").EnumerateArray().ToArray();
                Check(inventory.Select(i => i.GetProperty("itemID").GetInt32()).SequenceEqual(observed.MyItems));
                foreach (var item in inventory)
                {
                    int id = item.GetProperty("itemID").GetInt32();
                    var name = GuidePane.Catalog.FirstOrDefault(x => x.Kind == "Items" && x.Id == id.ToString())?.Name;
                    Console.WriteLine($"Live slot {item.GetProperty("slot").GetInt32()}: {id} {name} x{item.GetProperty("count").GetInt32()}");
                }
                Console.WriteLine($"Raw inventory matches Match.Parse: {inventory.Length} entries.");
            }
            var recentGames = new History(league);
            recentGames.Refresh(default).GetAwaiter().GetResult();
            foreach (var side in observed.Teams)
            {
                Console.WriteLine(side.Label + ": " + string.Join(", ", side.Players.Select(p => p.Champion + " " + roster.PlayerDetail(p))));
                Console.WriteLine(recentGames.Stats.Estimate(side.Players.Select(p => p.ChampionId), roster.QueueId));
                foreach (var p in side.Players)
                {
                    var stats = recentGames.Stats.PlayerStats(p.ChampionId, roster.QueueId);
                    if (stats != "") Console.WriteLine(p.Champion + " · " + stats);
                }
            }
            var ids = observed.Teams.SelectMany(t => t.Players).Select(p => p.ChampionId).Order().ToArray();
            var loaded = roster.Teams.SelectMany(t => t.Ids).Order().ToArray();
            if (roster.QueueId == 3140)
            {
                Check(observed.Mode == "PRACTICETOOL" && roster.Mine > 0 && observed.Me.ChampionId == roster.Mine &&
                    loaded.SequenceEqual(new[] { roster.Mine }) && roster.Details.Count == 0);
                Console.WriteLine($"Practice: only local pick shown during loading; matches Live. Live players: {ids.Length}.");
                if (args.Contains("--practice-render"))
                {
                    var practiceWindow = new MainWindow();
                    var safeTeams = observed.Teams.Select(t => t with
                    {
                        Players = t.Players.Select(p => p with { Name = p.IsMe ? "Local player" : "Other player" }).ToArray()
                    }).ToArray();
                    var safe = observed with { Teams = safeTeams, Me = safeTeams.SelectMany(t => t.Players).Single(p => p.IsMe) };
                    practiceWindow.Display(safe);
                    RenderPanel((FrameworkElement)practiceWindow.Content, "practice", 1104, 729);
                    Check(((ScrollViewer)practiceWindow.FindName("Dashboard")).Visibility == Visibility.Visible);
                    ((RadioButton)practiceWindow.FindName("RecapTab")).IsChecked = true;
                    var previewView = (ScrollViewer)practiceWindow.FindName("RecapView");
                    var previewSample = new Recap(safe, new());
                    previewView.DataContext = previewSample;
                    ((RadioButton)practiceWindow.FindName("Snapshot")).IsChecked = true;
                    RenderPanel((FrameworkElement)practiceWindow.Content, "practice-snapshot-preview", 1104, 729);
                    Check(previewView.Visibility == Visibility.Visible && previewSample.Items.Select(i => i.Id).SequenceEqual(safe.MyItems.Select(i => i.ToString())));
                    Console.WriteLine($"Snapshot preview only: {previewSample.Items.Length} item IDs matched in order, not a game-end event.");
                    practiceWindow.Close();
                    Console.WriteLine($"Offscreen WPF rendered with names removed: {raw.RootElement.GetProperty("allPlayers").GetArrayLength()} raw entries, {ids.Length} displayed players.");
                }
                return;
            }
            Console.WriteLine($"Roster: {loaded.Length} loading, {ids.Length} live. Same champions: {ids.SequenceEqual(loaded)}. Local champion match: {observed.Me.ChampionId == roster.Mine}.");
            if (Queues.BotRift(roster.QueueId))
            {
                var humans = raw.RootElement.GetProperty("allPlayers").EnumerateArray().Where(p => !p.GetProperty("isBot").GetBoolean()).ToArray();
                var humanSide = humans.Select(p => p.GetProperty("team").GetString()).Distinct().Single();
                var allies = humanSide == "ORDER" ? observed.Blue : observed.Red;
                var teammates = allies.Players.Select(p => p.ChampionId).Order().ToArray();
                Check(humans.Length > 0 && humans.Length == teammates.Length && teammates.SequenceEqual(loaded) &&
                    observed.Me.ChampionId == roster.Mine && allies.Players.Any(p => p.IsMe) && ids.All(id => id > 0));
                Console.WriteLine($"Co-op: {teammates.Length} human champions match loading. Live Client additionally reports {ids.Length - humans.Length} bots.");
                return;
            }
            Check(ids.SequenceEqual(loaded) && ids.All(id => id > 0) && observed.Me.ChampionId == roster.Mine);
            if (!observed.Arena)
            {
                Check(roster.Teams.Length == 2 && observed.Teams.All(t => roster.Teams.Any(r => r.Label == t.Label &&
                    r.Ids.Order().SequenceEqual(t.Players.Select(p => p.ChampionId).Order()))));
                Console.WriteLine("Loading and Live: both team assignments match.");
            }
            return;
        }
        if (args.Contains("--client-status"))
        {
            using var rootCert = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(App.Read("riotgames.pem"));
            using var local = LeagueClient.Connect(rootCert);
            var statusClient = new LeagueClient(local);
            if (args.Contains("--bot-queues"))
                foreach (var queue in statusClient.Queues(default).GetAwaiter().GetResult().Where(q => q.Group == "Co-op vs AI"))
                    Console.WriteLine($"{queue.Id} {queue.Label} {queue.Type} {queue.GameSelectModeGroup}");
            var phase = statusClient.Phase(CancellationToken.None).GetAwaiter().GetResult();
            Console.WriteLine($"League Client phase: {phase}");
            if (args.Contains("--lobby-read") && phase is "Lobby" or "Matchmaking")
            {
                var lobby = statusClient.CurrentLobby(default).GetAwaiter().GetResult();
                Console.WriteLine($"{DateTimeOffset.Now:O} Queue {lobby.GameConfig.QueueId} · leader {lobby.LocalMember.IsLeader} · position selector {lobby.Positions} · can search {lobby.CanSearch}");
            }
            return;
        }
        var lineup = new[] { 34, 103, 1, 2, 3, 4, 5, 6, 7, 8 }.Select((champion, i) => new
        {
            participant_id = i + 1, champion_id = champion, team_key = i % 2 == 0 ? "RED" : "BLUE", role = "MAGE", items = new[] { 3157 }
        });
        var gamePage = JsonSerializer.Serialize(new { id = "test", created_at = "", game_version = "16.24", game_type = "SOLORANKED", lineup });
        var basis = new Advice(34, "ranked", "16.24", [], [], []);
        var example = new Recommendation("Fixture", ["3157"], [], "", "", null) { MatchKey = "test", Participant = 1 };
        var verified = Meta.ReadTeam(gamePage, basis, example);
        Check(verified != null && verified.Allies.SequenceEqual(new[] { 1, 3, 5, 7 }));
        Check(Meta.ReadTeam(gamePage, basis, example with { Participant = 2 }) == null);
        Check(Meta.ReadTeam(gamePage, basis, example with { Items = ["1001"] }) == null);
        var teamFixture = new Meta.TeamSamples([], [verified], 1);
        Check(teamFixture.For([103]).Length == 0 && teamFixture.For([3, 5]).Length == 1);
        Console.WriteLine("Pro team fixtures passed: interleaved sides, player/item mismatch, no opponent-as-ally.");
        var snapshot = """
            <a href="/lol/summoners/kr/fixture"><img alt="Anivia" src="/champion/Anivia.png"></a>
            <span>3<!-- -->:<!-- -->05</span></div><div>Ranked Solo/Duo</div></div><div><div><div>Example</div></div><span>team</span><button>Spectate</button>
            """;
        Check(Meta.ParseLivePros(snapshot, "KR").Single().Contains("3:05"));
        Check(Meta.ParseLivePros("<p>There are currently no available games to spectate.</p>", "NA").Length == 0);
        try { Meta.ParseLivePros(snapshot, "VN"); throw new Exception("Wrong live region"); } catch (FormatException) { }
        try { Meta.SpectateUrl("KR&redirect=x"); throw new Exception("Unsafe region"); } catch (FormatException) { }
        var otp = """<a href="/lol/profile/VN2/fixture"><span>Name</span><span>#TAG</span></a>""";
        var rankedRow = """
            {"position":"mid","version":"16.24","id":"headerFilterRegion","selectedValue":"vn"}
            border-l-[6px] border-[var(--game-item-color-500)]
            <span>Ranked Solo/Duo</span><span>8 hours ago</span><b>Victory</b>/champion/Anivia.png
            <li class="rounded">/item/3157.png</li><li class="rounded-full">/item/3363.png</li>/champion/Ahri.png
            <a href="/lol/summoners/vn/fixture"><span>Name</span><span>#<!-- -->TAG</span></a>
            """;
        Recommendation[] Otp(string list) => Meta.ParseOneTricks(list, rankedRow, 34, "mid", "VN2", "vn");
        Check(Otp(otp).Single().Items.SequenceEqual(new[] { "3157" }));
        Check(Otp(otp.Replace("VN2", "KR")).Length == 0 && Otp(otp.Replace("TAG", "XYZ")).Length == 0);
        Check(Meta.ParseOneTricks(otp, rankedRow, 103, "mid", "VN2", "vn").Length == 0);
        Check(Meta.ParseOneTricks(otp, rankedRow, 34, "support", "VN2", "vn").Length == 0);
        Check(Meta.ParseOneTricks(otp, rankedRow.Replace("\"vn\"", "\"kr\""), 34, "mid", "VN2", "vn").Length == 0);
        var otpBody = JsonSerializer.Serialize(new { body = """{"data":[{"champion_id":34,"individual_position":"MIDDLE"}]}""" });
        var otpPage = $"<script type=\"application/json\" data-url=\"/otp_players?test\">{otpBody}</script>";
        Check(Meta.MatchesOtpRole(otpPage, 34, "mid") && !Meta.MatchesOtpRole(otpPage, 34, "support") &&
            !Meta.MatchesOtpRole(otpPage, 103, "mid") && !Meta.MatchesOtpRole(otp, 34, "mid"));
        Console.WriteLine("OTP role: match embedded stats and selected match page; reject wrong region, champion, missing or mismatched role.");
        Console.WriteLine("Public OTP cross-check, trinket exclusion and live source isolation passed.");
        var publicHtml = """
            <link rel="canonical" href="https://op.gg/lol/summoners/vn/Test-VN2">
            <h1><span>Test</span><span>#VN2</span></h1>
            <section><span>Ranked Solo/Duo</span><strong>Unranked</strong></section>
            <div>Update Last updated : 1 month ago Summary Style</div>
            <span>55 Ahri 622,091 pts</span>
            <script><section><span>Ranked Flex</span><strong>Gold 1 35 LP</strong></section></script>
            """;
        var publicData = Meta.ParsePublicProfile(publicHtml, "test#vn2", "VN2");
        Check(publicData.Solo == "Unranked" && publicData.Flex == "Not available" && publicData.Champions.Length == 0);
        Check(publicData.Mastery.Length == 1 && publicData.Mastery[0].Contains("Ahri") && publicData.Mastery[0].Contains("622,091 pts"));
        Check(publicData.Updated == "OP.GG page last updated 1 month ago");
        foreach (var (id, region) in new[] { ("Test#FAKE", "VN2"), ("Other#VN2", "VN2"), ("Test#VN2", "KR") })
            try { Meta.ParsePublicProfile(publicHtml, id, region); throw new Exception("Mismatched public profile"); }
            catch (FormatException) { }
        try { Meta.LookupPublic("bad", "VN2", default).GetAwaiter().GetResult(); throw new Exception("Bad Riot ID"); }
        catch (ArgumentException) { }
        Console.WriteLine("OP.GG: rejected mismatched player, tag, region and invalid ID; scripts ignored, unknown rank not shown as unranked.");
        var article = Meta.ParseArticle("""
            <h1>News &amp; guides</h1><header><span class="byline author"><time>Dec 13</time></span></header>
            <div class="article-content body"><h2>Heading</h2><p>One <b>two</b></p><tr><th>A</th><th>B</th></tr></div>
            <section class="related more"><p>Exclude</p></section>
            """, false);
        Check(article.Title == "News & guides" && article.Byline == "Dec 13" && article.Parts.Length == 3);
        Check(article.Parts[0].Heading && article.Parts[1].Text == "One two" && article.Parts[2].Cells.SequenceEqual(new[] { "A", "B" }));
        try { Meta.ParseArticle("<h1>Missing article</h1>", false); throw new Exception("Accepted empty article"); }
        catch (FormatException) { }
        try { Meta.ReadArticle("../account", default).GetAwaiter().GetResult(); throw new Exception("Accepted unsafe path"); }
        catch (FormatException) { }
        var demo = App.Read("demo.json");
        var match = Match.Parse(demo);
        Check(match.Me?.Champion == "Ahri" && match.Me.Pace == 8.4.ToString("0.0"));
        Check(match.Blue.Kills == 17 && match.Red.Kills == 11 && match.Participation == "76%");
        Check(match.Clock == "18:42" && match.Blue.Players.Concat(match.Red.Players).All(p => p.Portrait != null));

        var data = JsonNode.Parse(demo);
        data["activePlayer"]["championStats"] = new JsonObject { ["maxHealth"] = 2400, ["armor"] = 72, ["magicResist"] = 53 };
        Check(Match.Parse(data.ToJsonString()).Defenses.Contains("Armor 72"));
        data["gameData"]["gameTime"] = 0;
        data["activePlayer"]["riotId"] = "Rain check#NA1";
        var red = Match.Parse(data.ToJsonString());
        Check(red.Me?.Pace == "—" && red.TeamKills == 11);
        data["activePlayer"] = new JsonObject { ["summonerName"] = "Riverlight" };
        Check(Match.Parse(data.ToJsonString()).Me?.Champion == "Ahri");
        data["allPlayers"][0]["riotId"] = "Riverlight#ALT";
        Check(Match.Parse(data.ToJsonString()).Me == null);
        data["activePlayer"]["riotId"] = "Riverlight#MID";
        Check(Match.Parse(data.ToJsonString()).Me?.Champion == "Ahri");
        try { Match.Parse("{}"); throw new Exception("Accepted empty response."); }
        catch (JsonException) { }

        var window = new MainWindow();
        var root = (FrameworkElement)window.Content;
        void Render(string name, int width, int height) => RenderPanel(root, name, width, height);
        // Same view in Vietnamese: catches missing keys and translated text that no longer fits.
        void RenderBoth(string name, int width, int height)
        {
            Render(name, width, height);
            Lang.Apply("vi");
            Render(name + "-vi", width, height);
            Lang.Apply("en");
        }
        static void RenderPanel(FrameworkElement root, string name, int width, int height)
        {
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();
            var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            image.Render(root);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using var output = File.Create(Path.Combine(Path.GetTempPath(), $"RiftLive-{name}.png"));
            png.Save(output);
        }
        if (args.Contains("--public-profile"))
        {
            var panel = (ProfilePane)window.FindName("LookupPane");
            var run = app.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    var fallback = (Button)panel.FindName("PublicSearch");
                    var publicReport = (ScrollViewer)panel.FindName("PublicReport");
                    ((RadioButton)window.FindName("ProfileTab")).IsChecked = true;
                    panel.PrepareLookup("Hide on bush#KR1");
                    ((ComboBox)panel.FindName("Platform")).SelectedItem = "KR";
                    Check(fallback.Visibility == Visibility.Collapsed && publicReport.DataContext == null);
                    await panel.SearchRiot(null, false);
                    Check(fallback.Visibility == Visibility.Visible && publicReport.DataContext == null &&
                        ((TextBlock)panel.FindName("Feedback")).Text.Contains("sends the entered Riot ID"));
                    Console.WriteLine("No key: OP.GG offered; no public result until explicit click.");
                    fallback.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(18));
                    while (!((DockPanel)panel.FindName("SearchBar")).IsEnabled) await Task.Delay(30, deadline.Token);
                    var result = (Meta.PublicProfile)publicReport.DataContext;
                    Check(result != null && publicReport.Visibility == Visibility.Visible && result.Level.StartsWith("Level ") &&
                        result.Solo.Contains(" LP") && result.Champions.Length > 0);
                    Console.WriteLine($"WPF OP.GG KR public page: account and server verified; level, solo LP, Flex status and {result.Champions.Length} champion rows.");
                    ((TextBox)panel.FindName("PlayerId")).Clear();
                    publicReport.DataContext = result with { Name = "Public profile   ·   KR" };
                    Render("opgg-profile", 1104, 729);
                    panel.PrepareLookup("Fixture#OTHER");
                    Check(publicReport.Visibility == Visibility.Collapsed && publicReport.DataContext == null);
                    Console.WriteLine("Cleared public profile before changing player.");
                }
                finally { app.Shutdown(); }
            });
            app.Run();
            run.Task.Unwrap().GetAwaiter().GetResult();
            return;
        }
        if (args.Contains("--screens"))
        {
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.Opacity = 0;
            window.Loaded += async (_, _) =>
            {
                async Task Wait(Func<bool> ready)
                {
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(24));
                    while (!ready()) await Task.Delay(100, deadline.Token);
                }
                var meta = (MetaPane)window.FindName("MetaView");
                var explore = (ExplorePane)window.FindName("Explore");
                var advice = (AdviceView)meta.FindName("Advice");
                var cards = (ItemsControl)advice.FindName("Cards");
                ((RadioButton)window.FindName("MetaTab")).IsChecked = true;
                ((ComboBox)meta.FindName("Mode")).SelectedIndex = 2;
                var search = (TextBox)meta.FindName("Search");
                search.Text = "Anivia";
                await Wait(() => cards.Items.Count > 0);
                search.Text = "Aniviax";
                Check(cards.Items.Count == 0);
                search.Text = "Anivia";
                await Wait(() => cards.Items.Count > 0);
                RenderBoth("meta", 1104, 729);
                ((ComboBox)advice.FindName("Sort")).SelectedIndex = 3;
                await Wait(() => cards.Items.Count > 0);
                var vs = (ComboBox)advice.FindName("Opponent");
                Check(vs.Items.Count > 1);
                vs.SelectedIndex = 1;
                Check(cards.Items.Count > 0 && cards.Items.Cast<Recommendation>().All(p => p.Opponent == (int)vs.SelectedValue));
                Render("pros", 1104, 729);
                var sort = (ComboBox)advice.FindName("Sort");
                var source = (TextBlock)advice.FindName("Source");
                ((ComboBox)meta.FindName("Mode")).SelectedIndex = 0;
                ((ComboBox)meta.FindName("Role")).SelectedItem = "mid";
                await Wait(() => cards.Items.Count > 0 && source.Text.Contains("Ranked"));
                search.Text = "Anivia";
                await Wait(() => cards.Items.Count > 0 && ((TextBlock)advice.FindName("Header")).Text.StartsWith("Anivia"));
                ((ComboBox)advice.FindName("OtpRegion")).SelectedItem = "VN2";
                foreach (int selection in new[] { 3, 4, 5, 6 })
                {
                    sort.SelectedIndex = selection;
                    await Wait(() => !source.Text.StartsWith("Loading"));
                    var results = cards.Items.Cast<Recommendation>().ToArray();
                    Console.WriteLine($"WPF Anivia mid · {sort.SelectedItem}: {source.Text} · {results.Length} rows");
                    Check(!source.Text.Contains("unavailable") && (selection == 5 || results.Length > 0));
                    if (selection == 3)
                    {
                        Check(results[0].Played != null && results[0].Region.Length > 0);
                        ((TextBox)advice.FindName("ProSearch")).Text = results[0].Region;
                        Check(cards.Items.Count > 0);
                    }
                    if (selection == 4) Check(results.All(p => p.Played == null && p.Items.Length > 0));
                    if (selection == 5) Check(results.All(p => p.Region == "VN2" && p.Position == "mid"));
                    if (selection == 6) Render("masters", 1104, 729);
                }
                sort.SelectedIndex = 7;
                var styles = (ComboBox)advice.FindName("Styles");
                await Wait(() => styles.Items.Count > 0 || !source.Text.StartsWith("Loading"));
                Check(styles.Items.Count > 0 && cards.Items.Count > 0);
                var before = cards.ItemsSource;
                styles.SelectedIndex = styles.Items.Count - 1;
                if (styles.Items.Count > 1) Check(!ReferenceEquals(before, cards.ItemsSource));
                Console.WriteLine($"WPF Anivia mid: {styles.Items.Count} verified playstyles · {cards.Items.Count} linked groups");
                Render("styles", 1104, 729);
                sort.SelectedIndex = 8;
                await Wait(() => !source.Text.StartsWith("Loading"));
                var ally = (ComboBox)advice.FindName("Ally");
                Check(ally.Items.Count > 0 && cards.Items.Count > 0);
                Console.WriteLine("WPF Builds with allies: " + source.Text);
                if (ally.Items.Count > 1)
                {
                    var shown = cards.ItemsSource;
                    ally.SelectedIndex = 1;
                    Check(!ReferenceEquals(shown, cards.ItemsSource));
                }
                ((ComboBox)meta.FindName("Topic")).SelectedItem = "Live pro games";
                var details = (TextBlock)meta.FindName("Details");
                await Wait(() => details.Text.StartsWith("OP.GG · KR") || details.Text.Contains("unavailable"));
                Check(details.Text.StartsWith("OP.GG · KR"));
                Console.WriteLine("WPF spectate: " + details.Text.Split('\n')[0]);
                ((RadioButton)window.FindName("ExploreTab")).IsChecked = true;
                ((ListBox)explore.FindName("Sections")).SelectedValue = "Mayhem · Augments";
                await Wait(() => ((ListBox)explore.FindName("Lines")).Items.Count > 0);
                RenderBoth("explore", 1104, 729);
                var ranked = await Meta.Browse("Ranked · Champion stats", default);
                Check(ranked.Any(row => row.Champions.Length == 1));
                var sections = (ListBox)explore.FindName("Sections");
                var lines = (ListBox)explore.FindName("Lines");
                var body = (StackPanel)explore.FindName("ArticleBody");
                var contents = (ComboBox)explore.FindName("Contents");
                foreach (var section in new[] { "New Dawn", "Articles", "News", "Guides", "Mayhem · Update" })
                {
                    sections.SelectedValue = section;
                    await Wait(() => lines.Items.Count > 0);
                    lines.SelectedIndex = 0;
                    ((Button)explore.FindName("Read")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Wait(() => body.Children.Count > 2 || body.Children.OfType<TextBlock>().Any(p => p.Text.Contains("unavailable")));
                    Check(body.Children.Count > 2);
                    Console.WriteLine($"{section}: {body.Children.Count} blocks, {contents.Items.Count - 1} headings");
                    if (section == "New Dawn")
                    {
                        Check(contents.Items.Count > 1 && body.Children.OfType<System.Windows.Controls.Primitives.UniformGrid>().Any());
                        Render("reader", 1104, 729);
                        contents.SelectedIndex = 1;
                        await Wait(() => ((ScrollViewer)explore.FindName("ArticleScroll")).VerticalOffset > 0);
                    }
                    ((Button)explore.FindName("BackButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(lines.SelectedIndex == 0 && body.Children.Count == 0);
                }
                Console.WriteLine("Meta, public pro builds, Explore and article navigation loaded in WPF.");
                window.Close();
            };
            app.Run(window);
            return;
        }
        if (args.Contains("--history"))
        {
            using var cert = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(App.Read("riotgames.pem"));
            using var client = LeagueClient.Connect(cert);
            var history = new History(new LeagueClient(client));
            history.Refresh(default).GetAwaiter().GetResult();
            var latestGame = history.Games.First();
            var folder = Directory.CreateTempSubdirectory();
            Profile mine;
            try { mine = LocalProfile.Load(new LeagueClient(client), default, folder.FullName).GetAwaiter().GetResult(); }
            finally { folder.Delete(true); }
            Check(mine.Lp != null);
            Console.WriteLine($"League confirmed LP samples in current notifications: {mine.Lp.Entries.Length}");
            Check(mine.Level > 0 && mine.RiotId.Length > 0 && mine.Games.Count > 0);
            Console.WriteLine($"Local profile without key: {mine.Games.Count} games");
            if (latestGame.Me.Stats.AugmentIds.Any())
            {
                var names = Meta.AugmentNames(latestGame.Game.QueueId, default).GetAwaiter().GetResult();
                history.Games[0] = latestGame.NamedAugments(names);
                Console.WriteLine("Latest augments: " + history.Games[0].Me.Augments);
            }
            Console.WriteLine($"{history.Games.Length} results, latest: {latestGame.Title} · {latestGame.Game.Participants.Length} players");
            Console.WriteLine(history.Stats.Estimate(latestGame.Team.Select(p => p.ChampionId), latestGame.Game.QueueId));
            var self = latestGame.Me;
            Console.WriteLine(self.Summary + " · " + self.Stats.Damage + " · " + self.Stats.Misc);
            Console.WriteLine(latestGame.Performance + " · " + self.Badge + "\n" + latestGame.Benchmark);
            Console.WriteLine("Final inventory IDs: " + string.Join(", ", self.Stats.ItemIds));
            var inventories = history.Games.SelectMany(g => g.Game.Participants).Select(p => p.Stats).ToArray();
            Console.WriteLine($"Ward fields present / {inventories.Length} participants: placed {inventories.Count(s => s.WardsPlaced >= 0)}, cleared {inventories.Count(s => s.WardsKilled >= 0)}, control purchases {inventories.Count(s => s.VisionWardsBoughtInGame >= 0)}");
            Console.WriteLine($"Post-game items recognized: {inventories.Sum(s => s.Items.Length)} / {inventories.Sum(s => s.ItemIds.Count())}");
            Check(latestGame.Game.Participants.Any(p => p.ChampionId == self.ChampionId && p.ParticipantId == self.ParticipantId));
            foreach (var side in latestGame.Sides)
                Console.WriteLine(side.Label + ": " + string.Join("; ", side.Players.Select(p =>
                    $"{p.Champion?.Name} {p.Stats.Score.Line}, {p.Stats.Score.CreepScore} CS, {p.Stats.TotalDamageDealtToChampions} damage")));
            ((RadioButton)window.FindName("RecapTab")).IsChecked = true;
            var recent = (ComboBox)window.FindName("Recent");
            recent.ItemsSource = history.Games;
            recent.SelectedIndex = 0;
            RenderBoth("official", 1104, 729);
            var card = window.CardImage();
            Check(card.PixelWidth > 600 && card.PixelHeight > 150);
            var encoded = new PngBitmapEncoder();
            encoded.Frames.Add(BitmapFrame.Create(card));
            using (var output = File.Create(Path.Combine(Path.GetTempPath(), "RiftLive-share-card.png"))) encoded.Save(output);
            var selected = history.Games[0];
            Check(selected.Share.Contains(selected.Me.Summary) && selected.Share.Contains(selected.Title));
            foreach (var name in new[] { "CardStats", "CardItems", "CardAugments" })
            {
                if (name == "CardItems" && !selected.Me.Stats.Items.Any() || name == "CardAugments" && selected.Me.Augments == "") continue;
                var setting = (CheckBox)window.FindName(name);
                setting.IsChecked = false;
                Render("card-toggle", 1104, 729);
                var reduced = window.CardImage();
                Check(reduced.PixelHeight < card.PixelHeight && reduced.PixelWidth == card.PixelWidth);
                setting.IsChecked = true;
                Render("card-toggle", 1104, 729);
                Check(window.CardImage().PixelHeight == card.PixelHeight);
                Console.WriteLine($"Share card {name}: {card.PixelHeight} -> {reduced.PixelHeight} -> {card.PixelHeight} px, clipboard untouched.");
            }
            ((RadioButton)window.FindName("StatsTab")).IsChecked = true;
            Render("stats", 944, 590);
            return;
        }
        if (args.Contains("--replay"))
        {
            var frames = JsonSerializer.Deserialize<DraftSession[]>(Console.In.ReadToEnd(), new JsonSerializerOptions(JsonSerializerDefaults.Web));
            var draft = (DraftPane)window.FindName("Draft");
            var guideData = Meta.Get(34, "aram-mayhem", "", default).GetAwaiter().GetResult();
            var ranks = Meta.Tiers("aram-mayhem", default).GetAwaiter().GetResult();
            int choosing = 0, locked = 0;
            foreach (var frame in frames)
            {
                draft.ShowDraft(frame);
                draft.SetTiers(frame, ranks);
                if (frame.Choosing && choosing++ == 0) Render("replay-pick", 1104, 729);
                if (frame.Locked && frame.Me.ChampionId == 34 && locked++ == 0)
                {
                    draft.ShowSuggestion(guideData);
                    Check(((ComboBox)draft.FindName("Build")).Items.Count > 0);
                    Render("replay-build", 1104, 729);
                }
            }
            Check(choosing > 0 && locked > 0);
            Console.WriteLine($"Replayed {frames.Length} frames: {choosing} choosing, {locked} Anivia.");
            return;
        }
        var draftSettings = (DraftPane)window.FindName("Draft");
        var spellSetting = (CheckBox)window.FindName("SpellSetting");
        Check(spellSetting.IsChecked == false);
        spellSetting.IsChecked = true;
        Check(((CheckBox)draftSettings.FindName("AutoSpells")).IsChecked == true);
        var settings = (Border)window.FindName("Settings");
        settings.Visibility = Visibility.Visible;
        RenderBoth("settings", 1104, 729);
        var mark = (FrameworkElement)spellSetting.Template.FindName("Mark", spellSetting);
        Check(mark.Visibility == Visibility.Visible);
        spellSetting.IsChecked = false;
        Check(mark.Visibility == Visibility.Hidden);
        var close = (Button)window.FindName("SettingsClose");
        var scroll = (DependencyObject)spellSetting;
        while (scroll is not ScrollViewer) scroll = VisualTreeHelper.GetParent(scroll);
        var closeY = close.TranslatePoint(new Point(), settings).Y;
        ((ScrollViewer)scroll).ScrollToEnd();
        root.UpdateLayout();
        Check(((ScrollViewer)scroll).VerticalOffset > 0 && close.TranslatePoint(new Point(), settings).Y == closeY);
        foreach (var panel in new[] { settings, (Border)window.FindName("FindPanel") })
        {
            panel.Visibility = Visibility.Visible;
            root.UpdateLayout();
            void MouseDownOn(UIElement target) => target.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                { RoutedEvent = System.Windows.Input.Mouse.PreviewMouseDownEvent });
            MouseDownOn(panel == settings ? close : (TextBox)window.FindName("Find"));
            Check(panel.Visibility == Visibility.Visible);
            MouseDownOn((UIElement)window.FindName("LiveTab"));
            Check(panel.Visibility == Visibility.Collapsed);
        }
        Render("waiting", 1104, 729);
        var navFirst = (RadioButton)window.FindName("LiveTab");
        var navNext = (RadioButton)window.FindName("PlayTab");
        var navLast = (RadioButton)window.FindName("RecapTab");
        double Gap() => navNext.TranslatePoint(new Point(), root).Y - navFirst.TranslatePoint(new Point(), root).Y - navFirst.ActualHeight;
        Check(Gap() >= 9);
        RenderBoth("waiting-small", 944, 521);
        var message = (TextBlock)window.FindName("Message");
        Check(message.ActualWidth > 0 && message.TranslatePoint(new Point(message.ActualWidth, 0), root).X < root.ActualWidth / 2);
        Check(navLast.TranslatePoint(new Point(0, navLast.ActualHeight), root).Y <= 521 && Gap() > 0);
        Console.WriteLine($"Sidebar: nine tabs fit at 944x521, compact gap {Gap():0.#} DIP.");
        foreach (var key in new[] { "BodyFont", "DisplayFont" })
        {
            var family = (FontFamily)window.FindResource(key);
            var face = new Typeface(family, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            Check(face.TryGetGlyphTypeface(out var glyph) && glyph.FontUri.AbsoluteUri.Contains("/Fonts/Barlow", StringComparison.OrdinalIgnoreCase));
        }
        void Click(string name) => ((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click("PreviewButton");
        Check(ReferenceEquals(window.DataContext, ((FrameworkElement)window.FindName("Waiting")).DataContext));
        Check(window.DataContext is Match && ((TextBlock)window.FindName("Status")).Text == "Demo data");
        Render("demo", 1104, 729);
        Check(((ScrollViewer)window.FindName("Dashboard")).ScrollableHeight == 0);
        Click("ExitDemo");
        Check(window.DataContext == null);
        Click("PreviewButton");
        window.Display(red);
        Check(((TextBlock)window.FindName("Status")).Text == "Live match");
        Render("small", 944, 640);
        ((RadioButton)window.FindName("MetaTab")).IsChecked = true;
        RenderBoth("meta-offline", 944, 521);
        ((RadioButton)window.FindName("ExploreTab")).IsChecked = true;
        RenderBoth("explore-offline", 944, 521);
        var detected = RiotSettings.DetectPlatform();
        Console.WriteLine($"Detected platform: {detected ?? "fallback"}");
        var pane = (ProfilePane)window.FindName("LookupPane");
        ((RadioButton)window.FindName("ProfileTab")).IsChecked = true;
        Render("profile", 1104, 729);
        // Same pane in Vietnamese: catches empty fields from missing keys and text that no longer fits.
        Lang.Apply("vi");
        Render("profile-vi", 1104, 729);
        Lang.Apply("en");
        Check((string)((ComboBox)pane.FindName("Platform")).SelectedItem == (detected ?? "VN2"));
        var searchInput = (TextBox)window.FindName("Find");
        var hits = (ListBox)window.FindName("Hits");
        searchInput.Text = "Anivia";
        Check(hits.Items.Count > 0);
        searchInput.Text = "Fixture#TAG";
        Check(hits.Items.Count == 1);
        Console.WriteLine("Ctrl+K search results for champion and Riot ID; article parser and path validation passed.");
        var report = (ScrollViewer)pane.FindName("Report");
        var fallback = (Button)pane.FindName("PublicSearch");
        pane.SearchRiot(null, false).GetAwaiter().GetResult();
        Check(fallback.Visibility == Visibility.Visible && ((ScrollViewer)pane.FindName("PublicReport")).DataContext == null);
        pane.PrepareLookup("Fixture#TAG");
        pane.SearchRiot(null, true).GetAwaiter().GetResult();
        Check(fallback.Visibility == Visibility.Collapsed);
        var fake = new FakeRiot();
        using var http = new HttpClient(fake);
        var api = new RiotApi(http);
        Profile Lookup() => api.Lookup("River Light#MID", "VN2", "fixture", CancellationToken.None).GetAwaiter().GetResult();
        var profile = Lookup();
        Check(profile.Level == 120 && profile.Solo.RankName == "II" && profile.Flex == null);
        Check(profile.Games.Count == 10 && profile.Games[0].Stats.CreepScore == 206);
        Check(profile.Games[0].Duration == "30:00" && fake.Requests == 14);
        fake.Code = HttpStatusCode.Forbidden;
        // A fresh instance: the 30 s cache keeps a repeated lookup of the same URLs off the wire.
        try { new RiotApi(http).Lookup("River Light#MID", "VN2", "fixture", CancellationToken.None).GetAwaiter().GetResult(); throw new Exception("Expected 403"); }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Forbidden) { }
        fake.Code = HttpStatusCode.TooManyRequests;
        var limited = new RiotApi(http);
        for (var i = 0; i < 2; i++)
        {
            try { limited.Lookup("River Light#MID", "VN2", "fixture", CancellationToken.None).GetAwaiter().GetResult(); throw new Exception("Expected rate limit"); }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests) { }
        }
        Check(fake.Requests == 16);
        fake.Code = HttpStatusCode.OK;
        report.DataContext = profile;
        report.Visibility = Visibility.Visible;
        ((Border)pane.FindName("KeyPanel")).Visibility = Visibility.Collapsed;
        ((TextBox)pane.FindName("PlayerId")).Text = profile.RiotId;
        window.Display(null);
        Render("history", 1104, 729);
        Check(ReferenceEquals(report.DataContext, profile) && pane.Visibility == Visibility.Visible);
        Check(profile.Games[0].Players.Length == 2 && profile.Games[0].Players[0].Team == "Blue");
        hits.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0,
            System.Windows.Input.MouseButton.Left) { RoutedEvent = Control.MouseDoubleClickEvent });
        Check(((TextBox)pane.FindName("PlayerId")).Text == "Fixture#TAG" && report.DataContext == null &&
            report.Visibility == Visibility.Collapsed);
        Console.WriteLine("Riot ID navigation cleared the previous profile before a new search.");
        var partialHandler = new FakeRiot { LimitOn = 7 };
        using var partialHttp = new HttpClient(partialHandler);
        var partial = new RiotApi(partialHttp).Lookup("River Light#MID", "VN2", "fixture", CancellationToken.None).GetAwaiter().GetResult();
        Check(partial.Warning != null && partial.Games.Count == 2);
        new RiotApi(http).CheckAccess("VN2", "fixture", CancellationToken.None).GetAwaiter().GetResult();

        var tracker = new MatchTracker();
        Check(tracker.Observe(match) == null && tracker.Observe(null) == null);
        data["gameData"]["gameTime"] = 1200;
        data["allPlayers"][2]["scores"]["creepScore"] = 162;
        var latest = Match.Parse(data.ToJsonString());
        Check(tracker.Observe(latest) == null);
        Check(tracker.Observe(null) == null && tracker.Observe(null) == null);
        var recap = tracker.Observe(null);
        Check(recap?.Last == latest && recap.Chart.Count == 2 && tracker.Observe(null) == null);
        Check(tracker.Observe(latest with { GameId = 41 }) == null);
        Check(tracker.Observe(latest with { GameId = 42 })?.Last.GameId == 41);
        Console.WriteLine("Separate snapshots for distinct match IDs with identical player, champion and clock.");
        ((RadioButton)window.FindName("RecapTab")).IsChecked = true;
        ((TextBlock)window.FindName("NoRecap")).Visibility = Visibility.Collapsed;
        var view = (ScrollViewer)window.FindName("RecapView");
        view.DataContext = recap;
        view.Visibility = Visibility.Visible;
        RenderBoth("recap", 1104, 729);

        var guide = (GuidePane)window.FindName("Guide");
        ((RadioButton)window.FindName("LibraryTab")).IsChecked = true;
        var results = (ListBox)guide.FindName("Results");
        var query = (TextBox)guide.FindName("Query");
        var kind = (ComboBox)guide.FindName("Kind");
        Check(results.Items.Count == 173);
        query.Text = "Ahri";
        Check(results.Items.Count == 1 && ((GuideEntry)results.SelectedItem).Details.Length == 5);
        Check(((TextBlock)guide.FindName("Count")).Text.EndsWith("1 result"));
        RenderBoth("library", 1104, 729);
        query.Text = "";
        kind.SelectedValue = "Items";
        Check(results.Items.Count == 480 && results.Items.Cast<GuideEntry>().All(x => x.Portrait != null));
        query.Text = "Infinity Edge";
        Check(((GuideEntry)results.SelectedItem).Details.Any(x => x.Title == "Recipe"));
        Render("items", 944, 650);
        query.Text = "";
        kind.SelectedValue = "Runes";
        Check(results.Items.Count == 62 && results.Items.Cast<GuideEntry>().All(r => r.Portrait != null));
        Check(Loadout.Spells.Keys.All(id => Loadout.Spell(id).Portrait != null));
        var spell = (ComboBox)draftSettings.FindName("SpellA");
        spell.SelectedValue = 4;
        Check(spell.Text == "Flash");
        Check(Loadout.Icons(["", "missing"]).Single().Portrait == null);
        ((RadioButton)window.FindName("BuildTab")).IsChecked = true;
        ((TextBox)guide.FindName("BuildName")).Text = "Mid lane";
        ((ComboBox)guide.FindName("Champion")).SelectedValue = "Ahri";
        var items = (Panel)guide.FindName("Items");
        ((ComboBox)items.Children[0]).SelectedValue = "3089";
        ((ComboBox)guide.FindName("Primary")).SelectedItem = "Sorcery";
        var secondary = (Panel)guide.FindName("SecondaryRunes");
        Check(secondary.Children.Count == 3);
        ((ComboBox)secondary.Children[0]).SelectedIndex = 1;
        ((ComboBox)secondary.Children[2]).SelectedIndex = 2;
        RenderBoth("builds", 1104, 729);
        foreach (ComboBox box in items.Children.Cast<ComboBox>().Concat(secondary.Children.Cast<ComboBox>()))
        {
            var selection = (ContentPresenter)box.Template.FindName("Selection", box);
            var label = (TextBlock)box.ItemTemplate.FindName("Label", selection);
            Check(label.Text == ((GuideEntry)box.SelectedItem).Name);
        }
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            string[] Choices(Panel panel) => panel.Children.Cast<ComboBox>().Select(c => (string)c.SelectedValue).ToArray();
            var runes = Choices((Panel)guide.FindName("PrimaryRunes")).Concat(Choices(secondary)).ToArray();
            var build = new PlayerBuild("Mid lane", "Ahri", Choices(items), "Sorcery",
                (string)((ComboBox)guide.FindName("Secondary")).SelectedItem, runes);
            build.Save(file, []);
            var saved = PlayerBuild.Read(file);
            Check(saved.Single().Runes.SequenceEqual(runes) && saved.Single().Items[0] == "3089");
            build.Save(file, saved);
            Check(PlayerBuild.Read(file).Count == 1);
            File.WriteAllText(file, "not json");
            try { PlayerBuild.Read(file); throw new Exception("Expected corrupt build error."); }
            catch (JsonException) { }
        }
        finally { File.Delete(file); }
        FeatureChecks.Run(window, Render);
        PlayChecks.Run(window, Render);
        DraftChecks.Run(window, Render);
        window.Close();
        app.Shutdown();
        Console.WriteLine("Live, profiles, partial history, library, builds, recap and WPF renders passed.");
    }

    class FakeRiot : HttpMessageHandler
    {
        public int Requests;
        public int LimitOn;
        public HttpStatusCode Code = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            if (Requests == LimitOn) Code = HttpStatusCode.TooManyRequests;
            Check(request.Headers.GetValues("X-Riot-Token").Single() == "fixture");
            string path = request.RequestUri.AbsoluteUri;
            string json = path switch
            {
                "https://vn2.api.riotgames.com/lol/status/v4/platform-data" => """{"id":"VN2"}""",
                "https://asia.api.riotgames.com/riot/account/v1/accounts/by-riot-id/River%20Light/MID" =>
                    """{"puuid":"user","gameName":"River Light","tagLine":"MID"}""",
                "https://vn2.api.riotgames.com/lol/summoner/v4/summoners/by-puuid/user" =>
                    """{"summonerLevel":120}""",
                "https://vn2.api.riotgames.com/lol/league/v4/entries/by-puuid/user" =>
                    """[{"queueType":"RANKED_SOLO_5x5","tier":"GOLD","rank":"II","leaguePoints":71,"wins":9,"losses":6}]""",
                "https://sea.api.riotgames.com/lol/match/v5/matches/by-puuid/user/ids?start=0&count=10" =>
                    JsonSerializer.Serialize(Enumerable.Range(1, 11).Select(i => $"VN2_{i}")),
                _ when path.StartsWith("https://sea.api.riotgames.com/lol/match/v5/matches/VN2_") =>
                    JsonSerializer.Serialize(new { info = new { gameStartTimestamp = 1710000000000L, gameDuration = 1800,
                        queueId = 420, participants = new object[] { new { puuid = "other", teamId = 200, championName = "Ezreal" },
                        new { puuid = "user", teamId = 100, riotIdGameName = "River Light", championName = Requests % 2 == 1 ? "Ahri" : "Viktor", win = Requests % 2 == 1,
                            kills = 6, deaths = 2, assists = 7, totalMinionsKilled = 200, neutralMinionsKilled = 6, goldEarned = 13715 } } } }),
                _ => throw new Exception("Unexpected Riot route.")
            };
            return Task.FromResult(new HttpResponseMessage(Code) { Content = new StringContent(json) });
        }
    }
}
