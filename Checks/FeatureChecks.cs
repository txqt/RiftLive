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
        Check(Meta.RoleLabel("<img src=\"role-jungle.svg\" alt=\"Jungle\" width=\"28\" height=\"28\" class=\"role-icon\"/>") == "Jungle" &&
            Meta.RoleLabel("<td>Sion</td>") == "", "Explore rows keep the role shown in the header");
        Check(Queues.ModeFor(480) == "ranked" && Queues.ModeFor(710) == "ranked" && Queues.ModeFor(1750) == "arena", "Queue guides");
        Check(Queues.ModeFor(890) == "ranked" && Queues.ModeFor(2400) == "aram-mayhem" && Queues.ModeFor(450) == "aram" &&
            Queues.ModeFor(4310) == "classic" && Queues.ModeFor(900) == "urf" && Queues.ModeFor(9999) == null, "Mode by queue");
        Check(Queues.QueueLabel(2400) == "ARAM Mayhem" && Queues.QueueLabel(890) == "Co-op vs AI · Intermediate" &&
            Queues.QueueLabel(9999, "Fallback") == "Fallback" && Queues.QueueLabel(9999) == "Match", "Queue label and fallback");
        Check(Queues.Lane("Middle") == "mid" && Queues.Lane("BOTTOM") == "adc" && Queues.Lane("utility") == "support" &&
            Queues.Lane(null) == "" && Queues.LaneLabel("mid") == "Mid", "Lane tokens");
        var overlayMatch = Match.Parse(App.Read("demo.json"));
        Check(overlayMatch.Teams.SelectMany(t => t.Players).Any(p => p.CopyName.Contains('#')), "Player names copy the Riot ID tag");
        var overlayFit = Overlay.Fit(100, 50, 1920, 1080, 1.5);
        Check(overlayFit.Left == 100 / 1.5 && overlayFit.Width == 1280 && overlayFit.Height == 720,
            "Overlay should follow the game window at its DPI");
        var nextAdvice = new Advice(1, "ranked", "16.24", [new Recommendation("Core", ["3089", "3020"], [], "", "", null)], [], []);
        Check(LiveTips.NextItem(nextAdvice, [3089])?.Id == "3020" && LiveTips.NextItem(nextAdvice, [3089, 3020]) == null
            && LiveTips.NextItem(null, []) == null, "Next item skips owned items");
        var evolved = new Advice(1, "aram-mayhem", "16.24", [new Recommendation("Core", ["3004", "3042"], [], "", "", null)], [], []);
        Check(LiveTips.Owned(["3042"]).Contains("3004") && LiveTips.NextItem(evolved, [3042]) == null,
            "Owning the evolved item hides the item it was built from");
        Check(LiveTips.Owned(["3172"]).Contains("3006") && LiveTips.Owned(["3172"]).Contains("1001"),
            "The owned set follows a two-step upgrade chain");
        Check(LiveTips.Owned(["773006"]).Contains("3006") && LiveTips.Owned(["773006"]).Contains("1001"),
            "Owned items resolve across the normal and ARAM ids of the same name");
        var bootsAdvice = new Advice(1, "aram", "16.24", [new Recommendation("Boots", ["3047"], [], "", "", null)], [], []);
        Check(LiveTips.NextItem(bootsAdvice, [])?.Id == "3047" && LiveTips.NextItem(bootsAdvice, [773006]) == null,
            "Another pair of boots is not suggested once upgraded boots are owned");
        var bootsUpgrade = new Advice(1, "aram", "16.24", [new Recommendation("Boots", ["3006"], [], "", "", null)], [], []);
        Check(LiveTips.NextItem(bootsUpgrade, [1001])?.Id == "3006", "Upgrading the owned boots is still suggested");
        var zhonyaAugment = Augment.Find(1318)!;
        var zhonyaItem = LiveTips.RequiredItems(zhonyaAugment).First();
        var zhonyaAdvice = new Advice(1, "aram-mayhem", "16.24", [new Recommendation("Core", ["3020", zhonyaItem], [], "", "", null)], [], []);
        Check(LiveTips.NextItem(zhonyaAdvice, [])?.Id == "3020" && LiveTips.NextItem(zhonyaAdvice, [], zhonyaAugment)?.Id == zhonyaItem,
            "The chosen augment moves its item to the front");
        Check(LiveTips.NextItem(zhonyaAdvice, [], Augment.Find(1205))?.Id == "3020", "An augment without an item keeps the order");
        Check(MayhemAdvice.Anvil(true, false, false, 0, 0, 0)?.Shard == "Ability Power Shard" &&
            MayhemAdvice.Anvil(true, false, false, 0, 0, 3)?.Shard == "Magic Penetration Shard" &&
            MayhemAdvice.Anvil(false, true, false, 0, 0, 2)?.Shard == "Lethality Shard" &&
            MayhemAdvice.Anvil(true, true, false, 0, 0, 0)?.Shard == "Might Shard" &&
            MayhemAdvice.Anvil(false, false, false, 0, 0, 0) == null,
            "Stat Anvil shard follows damage type and enemy durability, and invents nothing");
        Check(MayhemAdvice.Anvil(1, new Match(12, "ARAM Mayhem", "10:00", [], null, "500")) == null,
            "Stat Anvil has nothing to say without an enemy team");
        Console.WriteLine("Stat Anvil: shard scored from champion damage and enemy durability, with a reason.");
        Check(MayhemAdvice.Elixir(true, false, false, 0, 0, 8, 1000, 3, 600, null) is { State: "BLOCKED", Elixir: "Elixir of Sorcery" } &&
            MayhemAdvice.Elixir(true, false, false, 0, 0, 9, 400, 3, 600, null) is { State: "LATER" } &&
            MayhemAdvice.Elixir(true, false, false, 0, 0, 9, 600, 2, 600, null) is { State: "BUY NOW" } &&
            MayhemAdvice.Elixir(true, false, false, 0, 0, 9, 0, 0, 600, 500) is { State: "ACTIVE" },
            "Elixir state follows level, gold, items and effect time");
        Check(MayhemAdvice.Elixir(false, true, false, 0, 0, 9, 600, 2, 600, null).Elixir == "Elixir of Wrath" &&
            MayhemAdvice.Elixir(true, false, false, 0, 0, 9, 600, 2, 600, null).Elixir == "Elixir of Sorcery" &&
            MayhemAdvice.Elixir(false, false, true, 0, 0, 9, 600, 2, 600, null).Elixir == "Elixir of Iron",
            "Elixir choice follows damage type and healing");
        Check(!MayhemAdvice.Boots(["Mercury's Treads", "Rabadon's Deathcap", "Zhonya's Hourglass", "Manamune", "Muramana", "Rylai's Crystal Scepter"], true, false).Sell,
            "Mercury's Treads are kept against a magic team");
        Check(MayhemAdvice.Boots(["Berserker's Greaves", "Rabadon's Deathcap", "Zhonya's Hourglass", "Manamune", "Muramana", "Rylai's Crystal Scepter"], false, false).Sell,
            "Ordinary boots are sold at a full build");
        Check(!MayhemAdvice.Boots(["Berserker's Greaves"], false, false).Sell, "No boots advice before a full build");
        Console.WriteLine("Mayhem hints: elixir state and choice; boots kept only when they counter the enemy team.");
        var leanAp = new MayhemAdvice.Lean(true, false, false, false);
        var leanAd = new MayhemAdvice.Lean(false, true, false, false);
        var leanDefense = new MayhemAdvice.Lean(false, false, false, true);
        Check(MayhemAdvice.Anvil(false, true, false, 0, 0, 0, leanAp)?.Shard == "Ability Power Shard" &&
            MayhemAdvice.Anvil(true, false, false, 0, 0, 2, leanAp)?.Shard == "Magic Penetration Shard" &&
            MayhemAdvice.Anvil(false, true, false, 0, 0, 2, leanAd)?.Shard == "Lethality Shard" &&
            MayhemAdvice.Anvil(false, true, false, 3, 0, 0, leanDefense)?.Shard == "Magic Resist Shard",
            "A chosen augment changes the Anvil shard, including penetration and defense");
        Check(MayhemAdvice.Elixir(true, false, false, 0, 0, 9, 600, 2, 600, null, new MayhemAdvice.Lean(false, false, true, false)).Elixir == "Elixir of Iron",
            "A healing augment prefers the Iron elixir");
        var pickPool = new[] { new MayhemAugment(1205, "Silver", 500, 0.52, 0.1, 0.5), new MayhemAugment(1318, "Gold", 500, 0.49, 0.1, 0.2) };
        var picks = MayhemAdvice.Pick([Augment.Find(1318)!, Augment.Find(1205)!], pickPool, true, false);
        Check(picks.Length == 2 && picks[0].Rank == 1 && picks[0].Augment.Id == 1205 && picks[0].Line.StartsWith("1. ") &&
            picks[0].Line.Contains("52.0") && picks[1].Rank == 2 && picks[1].Augment.Id == 1318,
            "The offered augments are ordered with their win rate");
        Check(MayhemAdvice.Pick([Augment.Find(1205)!], [], true, false).Length == 0, "No pick without stats");
        Check(AugmentSession.Toggle(0, 5) == (5, true) && AugmentSession.Toggle(5, 5) == (0, false) && AugmentSession.Toggle(5, 7) == (7, true),
            "Clicking a badge chooses it, clicking the chosen one clears it");
        Check(AugmentSession.ChosenLine(null) == "" && AugmentSession.ChosenLine(Augment.Find(1205))!.Contains("ADAPt"),
            "The chosen augment is shown in the panel");
        // The augment session is pure: offers, a choice and its reset, with no window and no OCR.
        var augmentSession = new AugmentSession();
        var offer = new[] { new AugmentReading(Augment.All[0], new Rect(0, 0, 10, 10)), new AugmentReading(Augment.All[1], new Rect(0, 20, 10, 10)) };
        augmentSession.Offer(offer);
        augmentSession.Choose(offer[0].Augment.Id);
        Check(augmentSession.ChosenId == offer[0].Augment.Id && augmentSession.View(overlayMatch, []).Badges.Single(b => b.Chosen).Reading == offer[0],
            "Chosen augment is shown among the badges");
        augmentSession.Offer(offer);
        Check(augmentSession.ChosenId == offer[0].Augment.Id, "Re-offering the same cards keeps the choice");
        augmentSession.Offer([offer[1]]);
        Check(augmentSession.ChosenId == 0, "A new offer drops the stale choice");
        augmentSession.Offer(offer);
        augmentSession.Choose(offer[0].Augment.Id);
        augmentSession.Choose(offer[0].Augment.Id);
        Check(augmentSession.ChosenId == 0, "Clicking the chosen badge clears it");
        augmentSession.Choose(offer[1].Augment.Id);
        augmentSession.CloseOffer();
        Check(augmentSession.Readings.Length == 0 && augmentSession.View(null, pickPool).Badges.Length == 0 &&
            augmentSession.ChosenId == offer[1].Augment.Id, "Late stats cannot resurrect a closed offer or erase a confirmed pick");
        augmentSession.Update(overlayMatch);
        Check(augmentSession.ChosenId == 0 && augmentSession.Readings.Length == 0 && augmentSession.View(overlayMatch, []).Hints == "",
            "A non-Mayhem match clears the session and its tips");
        augmentSession.Offer(offer);
        augmentSession.Choose(offer[0].Augment.Id);
        augmentSession.Update(null);
        Check(augmentSession.ChosenId == 0 && augmentSession.Readings.Length == 0, "Leaving the match clears the session");
        var elixirClock = new MayhemAdvice.ElixirClock();
        elixirClock.Update(600, 1500, "BUY NOW");
        elixirClock.Update(610, 1000, "BUY NOW");
        Check(elixirClock.DrunkAt == 610, "The elixir time comes from a 500 gold drop");
        elixirClock.Update(789, 1000, "WAIT");
        Check(elixirClock.DrunkAt == 610, "The elixir clock survives until three minutes");
        elixirClock.Update(790, 1000, "WAIT");
        Check(elixirClock.DrunkAt == null, "The elixir clock expires after three minutes");
        var enemy = new Match(11, "Classic", "10:00", [new Team("Blue team", "#75B6FF", []),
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
        var right = second with { Bounds = new Rect(310, 10, 100, 20) };
        Check(debounce.Feed([first, right])?.Length == 2 && debounce.Feed([right, first]) == null &&
            debounce.Feed([second, first with { Bounds = right.Bounds }])?.Length == 2,
            "A slot swap refreshes badges; OCR enumeration order does not");
        var patient = new AugmentWatch.Debounce(2, 3);
        Check(patient.Feed([first]) == null && patient.Feed([first]) is { Length: 1 }, "Debounce can wait for a repeated read");
        Console.WriteLine("Overlay: DPI-scaled game window placement, next item, enemy summary and augment debounce.");
        var titleCache = new AugmentReader.Titles();
        Check(!titleCache.Calibrate([first, right], 1, 0, 500, 200) && !titleCache.Calibrated,
            "Partial reads must not become a permanent two-slot layout");
        var bandPixels = new byte[400 * 200 * 4];
        var bandImage = BitmapSource.Create(400, 200, 96, 96, PixelFormats.Bgra32, null, bandPixels, 400 * 4);
        Check(titleCache.Fresh(bandImage) == null, "An uncalibrated band is not read by strips");
        titleCache.Calibrate([new AugmentReading(Augment.All[0], new Rect(50, 60, 120, 20)), new AugmentReading(Augment.All[1], new Rect(180, 62, 120, 20)),
            new AugmentReading(Augment.All[2], new Rect(300, 60, 120, 20))], 1, 0, 400, 200);
        Check(titleCache.Calibrated && titleCache.Count == 3, "Three card titles calibrate three strips");
        Check(titleCache.Fresh(bandImage) != null, "The first calibrated read goes through");
        Check(titleCache.Fresh(bandImage) == null, "An unchanged band is not OCRed twice");
        for (int y = 60; y < 80; y++)
            for (int x = 50; x < 170; x++)
                bandPixels[y * 400 * 4 + x * 4] = 255;
        var changedBand = BitmapSource.Create(400, 200, 96, 96, PixelFormats.Bgra32, null, bandPixels, 400 * 4);
        Check(titleCache.Fresh(changedBand) != null, "A changed band is read again");
        Console.WriteLine("Augment titles: full band read once, then only changed title strips; unchanged frames skipped.");
        var calibrationFile = Path.Combine(Path.GetTempPath(), $"riftlive-calibration-{Guid.NewGuid():N}.json");
        titleCache.Save(calibrationFile);
        var reloadedTitles = new AugmentReader.Titles();
        reloadedTitles.Load(calibrationFile);
        Check(reloadedTitles.Use(400, 200, 3) && reloadedTitles.Fresh(bandImage) != null, "Calibration round-trips through its file");
        Check(!reloadedTitles.Use(1280, 720), "An unknown window size falls back to a full scan");
        Check(reloadedTitles.Calibrate([new AugmentReading(Augment.All[0], new Rect(30, 60, 100, 20)), new AugmentReading(Augment.All[1], new Rect(140, 60, 100, 20)),
            new AugmentReading(Augment.All[2], new Rect(250, 60, 100, 20)), new AugmentReading(Augment.All[3], new Rect(330, 60, 60, 20))], 1, 0, 400, 200) &&
            reloadedTitles.Count == 4, "A four-card offer calibrates four strips");
        Check(reloadedTitles.Use(400, 200, 3) && reloadedTitles.Alternate(400, 200) && reloadedTitles.Count == 4 &&
            !reloadedTitles.Alternate(400, 200),
            "Both the three- and four-card layouts are remembered for one size, and a failed read never ping-pongs");
        File.Delete(calibrationFile);
        Console.WriteLine("Augment calibration: layouts kept per window size, reloaded next match, unknown size falls back.");
        var pace = new AugmentWatch.Pace();
        Check(pace.Interval(false) == 250, "Scan pace starts at the fast interval");
        pace.Record(100, true);
        pace.Record(100, false);
        Check(pace.Interval(false) == 500 && pace.Interval(true) == 250, "Slow OCR lengthens the idle interval; cards stay fast");
        for (int i = 0; i < 20; i++) pace.Record(1000, false);
        Check(pace.Interval(false) == 1200, "Scan pace caps the idle interval");
        Check(pace.Summary().Contains("22 reads") && pace.Summary().Contains("1 whole-band"), "Scan pace summary counts reads and whole-band scans");
        pace.Reset();
        Check(pace.Interval(false) == 250 && pace.Summary().Contains("0 reads"), "Scan pace resets per match");
        Console.WriteLine("Scan pace: interval follows measured OCR time, capped, with a per-match summary.");
        BitmapSource CardImage(byte red, byte green, byte blue)
        {
            var cardPixels = new byte[100 * 100 * 4];
            for (int y = 0; y < 100; y++)
                for (int x = 0; x < 100; x++)
                {
                    bool border = x is >= 10 and < 14 or >= 86 and < 90 || y is >= 10 and < 14 or >= 86 and < 90;
                    var (r, g, b) = border ? (red, green, blue) : ((byte)20, (byte)20, (byte)20);
                    int i = (y * 100 + x) * 4;
                    cardPixels[i] = b;
                    cardPixels[i + 1] = g;
                    cardPixels[i + 2] = r;
                    cardPixels[i + 3] = 255;
                }
            return BitmapSource.Create(100, 100, 96, 96, PixelFormats.Bgra32, null, cardPixels, 100 * 4);
        }
        var cardRect = new Rect(10, 10, 80, 80);
        Check(AugmentReader.FrameRarity(CardImage(150, 150, 150), cardRect) == "Silver" &&
            AugmentReader.FrameRarity(CardImage(180, 140, 80), cardRect) == "Gold" &&
            AugmentReader.FrameRarity(CardImage(90, 120, 160), cardRect) == null,
            "Card frame colour tells silver and gold apart, anything else is unknown");
        var masked = AugmentReader.Mask(CardImage(150, 150, 150), [new Rect(10, 10, 20, 20)]);
        var maskPixels = new byte[100 * 100 * 4];
        masked.CopyPixels(maskPixels, 100 * 4, 0);
        int MaskAt(int x, int y) => maskPixels[(y * 100 + x) * 4];
        Check(MaskAt(15, 15) == 0 && MaskAt(12, 50) == 150, "Masked regions are painted out, the rest is untouched");
        Console.WriteLine("Augment capture: own overlay regions masked; card frame colour classified or left unknown.");
        Check(Overlay.Shown(false, false) == Visibility.Hidden && Overlay.Shown(true, false) == Visibility.Visible &&
            Overlay.Shown(false, true) == Visibility.Visible, "The overlay hides outright when it has nothing to show");
        Console.WriteLine("Overlay idle: hidden (not transparent) with no tips and no badges.");
        Check(!Overlay.MayShow(true, true, false, false) && Overlay.MayShow(true, true, false, true) &&
            !Overlay.MayShow(false, true, false, true) && !Overlay.MayShow(true, false, false, true) && Overlay.MayShow(true, false, true, true),
            "The overlay window is only shown with content");
        Check(Overlay.MayShow(true, false, false, true, uncoveredOffer: true) &&
            !Overlay.MayShow(true, false, false, true, uncoveredOffer: false) &&
            !Overlay.MayShow(false, false, false, true, uncoveredOffer: true) &&
            !Overlay.MayShow(true, false, false, false, uncoveredOffer: true),
            "The first visible Mayhem offer needs no focus event; covered, disabled or empty overlays stay hidden");
        var clock = new MayhemAdvice.ElixirClock();
        clock.Update(600, 1200, "BUY NOW");
        Check(clock.DrunkAt == null, "No drink time before the gold is spent");
        clock.Update(610, 700, "BUY NOW");
        Check(clock.DrunkAt == 610, "A 500 gold drop marks the elixir drunk");
        clock.Update(800, 700, "LATER");
        Check(clock.DrunkAt == null, "The drink time expires after three minutes");
        Console.WriteLine("Overlay content: only shown when it has tips or badges; elixir time tracked from gold.");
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
        Check(rankedResult.Game.Participants.All(p => p.CopyName.Length > 0 && p.CopyHint.Contains(p.CopyName)),
            "Post-game names can be copied");
        Check(rankedResult.Game.Participants.All(p => p.RatingHint.Length > 0 && p.RatingHint.Contains("Damage")),
            "Every rated player explains the score");
        Console.WriteLine("Ratings: MVP on the winning side, SVP on the losing side, remaining players numbered.");
        var docA = new FinishedPlayer(1, 103, 100, new Totals(true, 8, 2, 4, 12000, 110, 10, 24000, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));
        var docB = new FinishedPlayer(2, 105, 200, new Totals(false, 4, 6, 2, 8000, 70, 10, 16000, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));
        var docLabels = Ratings.Labels(new FinishedGame(42, 2400, "KIWI", 1500, [docA, docB]));
        Check(Math.Abs(Ratings.Score(docA, [docA, docB]) - 39.6) < 0.001 && Math.Abs(Ratings.Score(docB, [docA, docB]) - 13.4) < 0.001 &&
            docLabels[1] == "MVP" && docLabels[2] == "SVP", "The documented rating example matches the code");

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
        var augmentCache = Path.Combine(Path.GetTempPath(), $"riftlive-augments-{Guid.NewGuid():N}.json");
        Check(MayhemAugment.Cached(augmentCache, 103) == null, "No cached Mayhem data before a prefetch");
        MayhemAugment.Store(augmentCache, 103, mayhem);
        Check(!File.ReadAllText(augmentCache).Contains("\"Info\""),
            "Mayhem cache must not serialize augment metadata or loaded WPF icons");
        Check(MayhemAugment.Cached(augmentCache, 103) is { Length: 2 } cached && cached[1].Name == mayhem[1].Name,
            "Cached Mayhem data comes back without a request");
        File.Delete(augmentCache);

        const string raw = """[["103","{\"augments\":{\"1205\":{\"rank\":2,\"total\":5,\"win_rate\":null,\"pick_rate\":\"0.21\"}}}"],"16.24","2026-12-20"]""";
        var syncFolder = Directory.CreateTempSubdirectory("riftlive-aramgg-").FullName;
        try
        {
            int requests = 0;
            Task Sync(string version, string body) => Aramgg.Sync(syncFolder, [103], version,
                _ => { requests++; return Task.FromResult(body); }, default);
            Sync("1", raw).GetAwaiter().GetResult();
            Sync("1", raw).GetAwaiter().GetResult();
            Check(requests == 1, "Same ARAMGG version costs no additional credits");
            try { Sync("2", "[]").GetAwaiter().GetResult(); }
            catch (JsonException) { }
            Sync("1", raw).GetAwaiter().GetResult();
            Check(requests == 2, "Failed update preserves the previous ARAMGG cache");
            Sync("2", raw).GetAwaiter().GetResult();
            Check(requests == 3, "New ARAMGG version refreshes missing data");

            var calls = new List<string>();
            var record = new { Champion = 103, Version = "2.1", Rows = Aramgg.Parse(raw, 103) };
            Aramgg.StaticFeed Feed(string version, bool demo = false) => new(syncFolder, (path, _) =>
            {
                calls.Add(path);
                return Task.FromResult(path == "manifest.json"
                    ? JsonSerializer.Serialize(new { Version = version, Champions = new[] { 103 }, Demo = demo })
                    : JsonSerializer.Serialize(record));
            });
            var staticFeed = Feed("2.1");
            Check(!staticFeed.Poll(0, default).GetAwaiter().GetResult() && staticFeed.Poll(103, default).GetAwaiter().GetResult() &&
                !staticFeed.Poll(103, default).GetAwaiter().GetResult() && calls.SequenceEqual(["manifest.json", "103.json"]),
                "Startup fetches just metadata; repeated polls for one champion reuse the static cache");
            var cacheFile = Path.Combine(syncFolder, "103.json");
            var prior = File.ReadAllText(cacheFile);
            calls.Clear();
            Check(!Feed("2.1").Poll(103, default).GetAwaiter().GetResult() && calls.SequenceEqual(["manifest.json"]),
                "A restart with the same version does not download champion data again");
            calls.Clear();
            Check(!Feed("demo-1", true).Poll(103, default).GetAwaiter().GetResult() && calls.SequenceEqual(["manifest.json"]),
                "Public smoke-test stats cannot influence recommendations");
            var offlineFeed = new Aramgg.StaticFeed(syncFolder, (_, _) => throw new HttpRequestException());
            Check(!offlineFeed.Poll(103, default).GetAwaiter().GetResult() &&
                !Feed("2.2").Poll(103, default).GetAwaiter().GetResult() && File.ReadAllText(cacheFile) == prior,
                "Network loss and version skew preserve the last known good snapshot");
        }
        finally { Directory.Delete(syncFolder, true); }
        var combined = MayhemAugment.ForOverlay(pickPool, Aramgg.Parse(raw, 103));
        var cards = new AugmentSession();
        cards.Offer([new(Augment.Find(1318)!, new Rect(0, 0, 10, 10)), new(Augment.Find(1205)!, new Rect(500, 0, 10, 10))]);
        var cardView = cards.View(null, combined);
        Check(cardView.Badges[0].Stat is { FromAramgg: false } &&
            cardView.Badges[1] is { Priority: true, Stat: { FromAramgg: true, Score: 0.75, WinRate: null, PickRate: 0.21 } } &&
            cardView.Picks.Contains("—") && cardView.Badges[1].Reading.Bounds.X == 500,
            "Ranked cards preserve OCR positions, fallback and unknown win rates");
        string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
        foreach (int count in new[] { 3, 4 })
        {
            var layout = Enumerable.Range(0, count).Select(i => new AugmentReading(
                Augment.All[i] with { Icon = null }, new Rect(280 + i * 240, 320, 80, 18))).ToArray();
            var localPool = MayhemAugment.ForOverlay(layout.Select((r, i) =>
                new MayhemAugment(r.Augment.Id, "Gold", 200, 0.55, 0.14, -i)).ToArray(), []);
            cards.Offer(layout);
            var shown = cards.View(null, localPool).Badges;
            Check(shown.Count(b => b.Priority) == 1 && shown[0].Stat.Score == 1 && shown[^1].Stat.Score == 0,
                "Local rankings span 0–100 with a single priority");
            foreach (var card in shown)
            {
                var badge = Overlay.CardBadge(card, 0.75, 1280, 720);
                var x = System.Windows.Controls.Canvas.GetLeft(badge);
                var y = System.Windows.Controls.Canvas.GetTop(badge);
                Check(x + badge.DesiredSize.Width / 2 == card.Reading.Bounds.Left + 40 &&
                    badge.DesiredSize.Width < 240 && y >= 0 && y + badge.DesiredSize.Height < 320,
                    "WPF badges fit above three or four OCR titles without overlapping");
            }
        }
        var opggBuild = Meta.Parse(Meta.Unescape(Fixture("opgg-build-103-aram-mayhem.html")), 103, "aram-mayhem");
        Check(opggBuild.Id == 103 && opggBuild.Mode == "aram-mayhem" && opggBuild.Patch.Length > 0 &&
            opggBuild.Rows.Length > 0 && opggBuild.Rows.Any(row => row.Kind == "Core" && row.Items.Length > 0),
            "OP.GG Mayhem build fixture parses into Advice");
        var opggPros = Meta.ParsePros(Fixture("opgg-probuilds-103.html"), 103);
        Check(opggPros.Length > 0 && opggPros.All(row => row.Items.Length > 0) && opggPros.Any(row => row.Patch.Length > 0),
            "OP.GG pro build fixture parses into the same Recommendation shape");
        var side = new OfferPanel();
        side.Resources["IconRow"] = window.FindResource("IconRow");
        side.Display(103, pickPool, opggBuild, true);
        var sideList = (ItemsControl)side.FindName("AugmentList");
        var sideItems = (ItemsControl)side.FindName("BuildList");
        Check(sideList.Items.Count == 2 && sideItems.Items.Count == 0, "Overlay starts on champion augments");
        ((ComboBox)side.FindName("Rarity")).SelectedIndex = 1;
        Check(sideList.Items.Count == 1, "Overlay rarity filters champion augments");
        var rarityBox = (ComboBox)side.FindName("Rarity");
        side.FilterOffer([first]);
        Check(Equals(rarityBox.SelectedValue, "Gold") && sideList.Items.Count == 1, "Offer selects Gold");
        side.FilterOffer([new AugmentReading(new Augment(997, "Test", "", "Prismatic"), first.Bounds)]);
        Check(sideList.Items.Count == 0, "Prismatic offer excludes Silver and Gold");
        side.FilterOffer([]);
        Check(Equals(rarityBox.SelectedValue, "Silver") && sideList.Items.Count == 1, "Closing restores manual rarity");
        ((RadioButton)side.FindName("BuildTab")).IsChecked = true;
        side.Measure(new Size(290, 480));
        side.Arrange(new Rect(0, 0, 290, 480));
        Check(sideItems.Items.Count > 0 && sideList.Items.Count == 0, "Overlay item tab renders live advice");
        side.Display(245, [], opggBuild, false);
        Check(sideItems.Items.Count == 0, "Previous champion builds are never shown");
        var arammeta = MayhemAugment.Parse(Fixture("arammeta-103.json"));
        Check(arammeta.Length > 0 && arammeta.All(row => row.Games >= 100), "ARAMMeta fixture parses into augment stats");
        var aramkit = MayhemAugment.ParseAramkit(Fixture("aramkit-103-champion-details.json"));
        Check(aramkit.Length > 50 && aramkit.All(row => row.Games >= 100 && row.WinRate is > 0 and < 1),
            "ARAMKit fixture parses into augment stats");
        foreach (var malformed in new Action[] { () => MayhemAugment.Parse("{}"), () => MayhemAugment.ParseAramkit("{}") })
            try { malformed(); throw new Exception("Accepted a malformed augment response"); }
            catch (JsonException) { }
        var merged = MayhemAugment.Merge(
            [new MayhemAugment(1, "Gold", 100, 0.55, 0.1, 0.9), new MayhemAugment(2, "Silver", 100, 0.52, 0.1, 0.5)],
            [new MayhemAugment(3, "Gold", 100, 0.53, 0.1, -1), new MayhemAugment(1, "Gold", 100, 0.6, 0.1, 0), new MayhemAugment(4, "Silver", 100, 0.51, 0.1, -2)]);
        Check(merged.Length == 4 && merged[0].Id == 1 && merged.Select(row => row.Id).Distinct().Count() == 4,
            "Two augment sources merge without duplicates, best standing first");
        Check(GuidePane.Catalog.Length > 0 && GuidePane.Catalog.All(entry => entry.Id.Length > 0 && entry.Name.Length > 0),
            "The bundled guide catalog keeps its shape");
        var sword = GuidePane.Catalog.Single(entry => entry.Id == "3031" && entry.Kind == "Items");
        Check(sword.Summary == sword.Details[0].Title && sword.Subtitle == "" &&
            GuidePane.Catalog.Any(entry => entry.Kind == "Champions" && entry.Subtitle.Length > 0),
            "Library hides a repeated item heading without losing champion roles or search text");
        Console.WriteLine($"Data fixtures: OP.GG build {opggBuild.Rows.Length} rows, {opggPros.Length} pro rows, {arammeta.Length} augment rows, {GuidePane.Catalog.Length} guide entries.");
        var lru = new Lru<string, int>(2, 100, TimeSpan.FromMinutes(10));
        lru.Set("a", 1, 10);
        lru.Set("b", 2, 10);
        Check(lru.TryGet("a", out _) && lru.Count == 2, "LRU keeps an entry that was just used");
        lru.Set("c", 3, 10);
        Check(!lru.TryGet("b", out _) && lru.TryGet("a", out _) && lru.Count == 2, "LRU evicts the least recently used entry");
        lru.Set("d", 4, 95);
        Check(lru.Count == 1 && lru.TryGet("d", out _) && lru.Bytes == 95, "LRU evicts by byte budget");
        var lruNow = DateTime.UtcNow;
        lru.Set("e", 5, 1, lruNow);
        lru.Sweep(lruNow.AddMinutes(11));
        Check(lru.Count == 0, "LRU sweeps idle entries");
        Console.WriteLine("Cache: LRU bounded by entries, bytes and idle time; champion traits use it.");
        Check(Meta.CacheKey(103, "aram", "") != Meta.CacheKey(103, "aram-mayhem", "") &&
            Meta.CacheKey(103, "aram-mayhem", "") != Meta.CacheKey(103, "arena", "") &&
            Meta.CacheKey(103, "aram", "") == Meta.CacheKey(103, "aram", ""),
            "Mode is part of the cached stats key");
        var mine = new PlayerBuild("Mine", "Ahri", [], "", "", []);
        var suggested = new PlayerBuild("Suggested", "Ahri", [], "", "", []);
        Check(Loadout.PreferSaved([mine], suggested)[0] == mine && Loadout.PreferSaved([], suggested)[0] == suggested,
            "The player's saved build comes before the suggestion");
        Console.WriteLine("Modes: stats cached per mode; saved builds ordered before the suggestion.");
        var palette = new ResourceDictionary { Source = new Uri("/RiftLive;component/Palette.xaml", UriKind.Relative) };
        Check(palette["Accent.Gold"] is SolidColorBrush goldBrush && goldBrush.Color == Palette.Color("Accent.Gold") &&
            Overlay.GradeColor("S") == goldBrush.Color, "Badge colour is the XAML token");
        Console.WriteLine("Palette: badge and rarity colours read from Palette.xaml.");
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
        Check(AugmentReader.Match("Dematerialize")?.Name == "Dematerialize" && AugmentReader.Match("Dematerializ") == null,
            "A close second name makes the read ambiguous unless it is exact");
        Check(AugmentReader.Match("Master of Dua1ity")?.Name == "Master of Duality", "OCR confusions are folded for an exact alias match");
        Check(AugmentReader.Match("Dematerializ", "Silver")?.Name == "Dematerialize" && AugmentReader.Match("Dematerializ", "Gold") == null,
            "The card frame colour settles a close name");
        Check(AugmentReader.Match("Start") == null && AugmentReader.Match("Stat") == null, "Short ASCII names need a near-perfect read");
        Check(AugmentReader.Match("bonus damage for every Master of Duality stack") == null &&
            AugmentReader.Match("Master of Duality ADAPt") == null,
            "Descriptions and two merged titles are not a single card");
        foreach (var (slots, missing, vi) in new[] { (3, -1, false), (4, -1, false), (4, 1, false), (4, -1, true) })
        {
            var band = new Canvas { Width = 1600, Height = 234, Background = Brushes.Black };
            string[] names = vi ? ["ADAPt", "Titan's Resolve", "Bread And Butter", "Overloaded"]
                : ["ADAPt", "Master of Duality", "Dematerialize", "Goredrink"];
            var regions = new AugmentReader.Titles();
            var initial = new List<AugmentReading>();
            for (int slot = 0; slot < slots; slot++)
            {
                var label = vi ? Augment.All.First(a => a.Name == names[slot]).Vietnamese : names[slot];
                var text = new TextBlock { Text = label, FontSize = 23, Foreground = Brushes.White };
                text.Measure(new Size(300, 50));
                double center = 800 + (slot - (slots - 1) / 2.0) * 320;
                Canvas.SetLeft(text, center - text.DesiredSize.Width / 2);
                Canvas.SetTop(text, 80);
                if (slot != missing) band.Children.Add(text);
                initial.Add(new(Augment.All[slot], new Rect(center - 35, 350, 70, 28)));
            }
            band.Measure(new Size(1600, 234));
            band.Arrange(new Rect(0, 0, 1600, 234));
            var frame = new RenderTargetBitmap(1600, 234, 96, 96, PixelFormats.Pbgra32);
            frame.Render(band);
            frame.Freeze();
            if (slots == 4)
                Check(!regions.Calibrate(initial.Take(3).ToArray(), 1, 270, 1600, 234),
                    "Three of four visible titles are not a centered three-card offer");
            Check(regions.Calibrate(initial.ToArray(), 1, 270, 1600, 234), "Complete layout learned");
            var expected = names.Take(slots).Where((_, i) => i != missing).ToArray();
            var rawFrame = new byte[1600 * 234 * 4];
            frame.CopyPixels(rawFrame, 1600 * 4, 0);
            for (int i = 3; i < rawFrame.Length; i += 4) rawFrame[i] = 0;
            var capture = BitmapSource.Create(1600, 234, 96, 96, PixelFormats.Bgra32, null, rawFrame, 1600 * 4);
            var paddle = PaddleTitles.Read(capture, null, 1.5, 180, default, out int detected);
            Check(detected == slots && paddle.Select(r => r.Augment.Name).SequenceEqual(expected),
                $"PaddleOCR {slots} slots: {string.Join(", ", paddle.Select(r => r.Augment.Name))} {PaddleTitles.Failure}");
            var buttons = new byte[1600 * 112 * 4];
            BitmapSource ButtonBand() => BitmapSource.Create(1600, 112, 96, 96, PixelFormats.Bgra32, null, buttons, 6400);
            Check(OfferLayout.Detect(frame, ButtonBand(), 900) == null, "Text alone cannot trigger automatic OCR");
            for (int i = 0; i < slots; i++)
            {
                int x = (int)(800 + (i - (slots - 1) / 2.0) * 320);
                for (int y = 69; y < (vi ? 70 : 90); y++)
                    Array.Fill(buttons, (byte)(vi ? 40 : 128), (y * 1600 + x - 30) * 4, 60 * 4);
            }
            var gate = OfferLayout.Detect(frame, ButtonBand(), 900);
            Check(gate?.Titles.Length == slots && gate.Buttons == slots && gate.Muted == (vi ? slots : 0),
                $"Reroll gate detected {gate?.Titles.Length} slots, {gate?.Buttons} buttons, {gate?.Muted} muted");
            var memory = new AugmentWatch.Slots();
            var dirty = memory.Pending(frame, gate.Titles, false);
            Check(dirty.Length == expected.Length, "Only readable slots need OCR");
            var liveCards = AugmentReader.ReadTitles(frame, dirty, 1.5, default, 180, 2).GetAwaiter().GetResult();
            memory.Merge(liveCards, 1.5);
            Check(memory.Readings.Select(r => r.Augment.Name).SequenceEqual(expected) &&
                memory.Pending(frame, gate.Titles, false).Length == 0, "Stable slots are reused at game DPI");
            memory.Pending(frame, gate.Titles, true);
            memory.Merge(liveCards.Skip(1).ToArray(), 1.5);
            Check(memory.Readings.Length == expected.Length, "Intermittent OCR misses retain unchanged text");
            var changed = AugmentReader.Mask(frame, [gate.Titles[0]]);
            memory.Pending(changed, gate.Titles, false);
            Check(memory.Readings.Select(r => r.Augment.Name).SequenceEqual(expected.Skip(1)) &&
                memory.Pending(frame, gate.Titles, false).SequenceEqual(gate.Titles.Take(1)),
                "Reroll clears only the changed slot and queues only its replacement");
            var scan = AugmentReader.ReadCards(frame, 1.5, default, 180, 2).GetAwaiter().GetResult();
            Check(scan.Select(r => r.Augment.Name).SequenceEqual(expected) && scan[0].Bounds.Y is >= 233 and < 250,
                $"First OCR scan at 150% DPI: {string.Join(", ", scan.Select(r => r.Augment.Name))}");
            var found = AugmentReader.ReadTitles(frame, regions.Fresh(frame), 1, default, 270, 2).GetAwaiter().GetResult();
            Check(found.Select(r => r.Augment.Name).SequenceEqual(expected)
                && found.Last().Bounds.X > 990 && found.All(r => r.Bounds.Y is >= 350 and < 380),
                $"Stacked OCR {slots} slots after a longer reroll, with gaps: {string.Join(", ", found.Select(r => r.Augment.Name))}");
        }
        Console.WriteLine("PaddleOCR: Vietnamese and English titles, 3/4 slots, missing middle, 150% DPI passed.");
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
        var practiceSnapshot = new Recap(practiceFeed with { MyItems = [2510, 3089, 3152, 3146, 4646, 4645, 3340] }, new());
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
        Check(api.GameLanguage(default).GetAwaiter().GetResult() == "vi", "OCR reads the game language independently of app language");
        var history = new History(api);
        history.Refresh(default).GetAwaiter().GetResult();
        Check(history.Stats.PlayerStats(34, 440).Contains("70% magic") && history.Stats.PlayerStats(34, 420) == "", "Champion damage by queue");
        Check(history.Stats.Estimate([34], 440).Contains("Magic 70%") && history.Stats.DamageSplit(34, 440).Contains("70% magic"), "Complete damage samples");
        var mayhemItem = (history.Games[0].Me.Stats with { Item6 = 220013 }).Items.Single();
        Check(mayhemItem.Id == "220013" && mayhemItem.Name == "Poro-Snax" && mayhemItem.Portrait != null, "Mayhem Poro-Snax");
        Console.WriteLine("Mayhem inventory fixture: 220013 Poro-Snax sprite available.");
        Check(!history.Stats.Estimate([34, 103], 440).Contains('%') && !history.Stats.Estimate([34, 0], 440).Contains('%'), "No partial team damage");
        // TeamStats is pure: fixture games, no HTTP handler and no window.
        var fixtureGame = new FinishedGame(9001, 440, "CLASSIC", 1800,
        [
            new FinishedPlayer(1, 34, 100, JsonSerializer.Deserialize<Totals>(
                """{"TotalDamageDealtToChampions":1000,"PhysicalDamageDealtToChampions":700,"MagicDamageDealtToChampions":300,"TotalMinionsKilled":150}""")!),
            new FinishedPlayer(2, 103, 100, JsonSerializer.Deserialize<Totals>(
                """{"TotalDamageDealtToChampions":500,"PhysicalDamageDealtToChampions":100,"MagicDamageDealtToChampions":400,"TotalMinionsKilled":50}""")!)
        ]);
        var pureStats = new TeamStats([fixtureGame]);
        Check(pureStats.DamageSplit(34, 440).Contains("70% physical") && pureStats.DamageSplit(34, 420) == "", "Pure damage split by queue");
        Check(pureStats.Estimate([34], 440).Contains("Physical 70%") && !pureStats.Estimate([34, 999], 440).Contains('%'), "Pure estimate: complete team only");
        Check(pureStats.PlayerStats(34, 440).Contains("CS/min"), "Pure pace");
        Console.WriteLine("TeamStats from fixture games: no client, no HTTP, no window.");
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
        Check(delayed.Games[0].Game.Participants.Single(p => p.ParticipantId == 2).Label.StartsWith("Test Player#TAG"),
            "Match details name the participant from participant identities");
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
        recapView.DataContext = new Recap(game with { GameId = 18 }, new());
        phase("WaitingForStats", api);
        Check(tab.IsChecked != true, "Unrelated snapshot must not open");
        recapView.DataContext = new Recap(game with { GameId = 19 }, new());
        var pending = typeof(MainWindow).GetMethod("ShowPendingSnapshot", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        pending.Invoke(after, [19L]);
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
        // The session alone: connect, roster load, ended game, history release. No window involved.
        var live = new LiveSession(CancellationToken.None);
        var started = live.Connect(api);
        Check(started.Length == 1 && started[0] is LiveEvent.SessionStarted { Api: not null } && live.History != null,
            "Session starts one history per client");
        Check(live.Connect(api).Length == 0, "Connecting the same client twice is a no-op");
        Check(live.Reset().Single() is LiveEvent.SessionStarted { Api: null } && live.History == null && live.Client == null,
            "Session resets to no client");
        live.Connect(api);
        var loaded = live.Apply("InProgress", api).GetAwaiter().GetResult();
        Check(loaded.Any(e => e is LiveEvent.RosterLoaded) && live.Roster?.GameId == 19, "In-progress roster loads");
        var ended = live.Apply("Lobby", api).GetAwaiter().GetResult();
        Check(ended.Any(e => e is LiveEvent.MatchEnded { GameId: 19 }) && live.Roster == null, "Leaving the game ends the roster");
        Check(ended.Any(e => e is LiveEvent.HistoryReady) && ended.Any(e => e is LiveEvent.ResultsReleased) && live.EndedGame == 0,
            "The ended game refreshes the history once and releases the result");
        Console.WriteLine("LiveSession: connect, roster, ended game and history release without a window.");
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
            Check(initial.Entries.Single().Role == "" && LpHistory.RoleLabel(initial.Entries.Single().Role) == "Unknown role", "Do not guess an early LP role");
            var different = ranked with { Me = me with { ChampionId = 999 } };
            Check(LpHistory.Merge(folder, "test-user", [different], []).Entries.Single().Role == "",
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
            ((CheckBox)saved.FindName("OfferBadges")).IsChecked = false;
            Check(Preferences.Load(file) is { OfferPanel: true, OfferBadges: false, AutoFilter: true }, "Overlay toggles are independent");
            ((CheckBox)saved.FindName("OfferPanel")).IsChecked = false;
            ((CheckBox)saved.FindName("AutoFilter")).IsChecked = false;
            var prefs = Preferences.Load(file);
            Check(prefs.FocusOnLock && prefs.Spells && prefs.Build == 3 && prefs.Flash == 2 && !prefs.CardStats && !prefs.Runes, "Preference save");
            var restored = new MainWindow(file);
            Check(((CheckBox)restored.FindName("OfferBadges")).IsChecked == false &&
                ((CheckBox)restored.FindName("OfferPanel")).IsChecked == false &&
                ((CheckBox)restored.FindName("AutoFilter")).IsChecked == false, "Overlay settings survive a restart");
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
        Lang.Apply("vi");
        Check(Lang.T("Nav.Live") == "Trận đấu" && Lang.T("Shell.Copied", "X") == "Đã copy X", "Vietnamese strings load");
        var english = new ResourceDictionary { Source = new Uri("/RiftLive;component/Strings.en.xaml", UriKind.Relative) };
        var vietnamese = new ResourceDictionary { Source = new Uri("/RiftLive;component/Strings.vi.xaml", UriKind.Relative) };
        var englishKeys = english.Keys.Cast<object>().Select(k => k.ToString()!).Order().ToArray();
        var vietnameseKeys = vietnamese.Keys.Cast<object>().Select(k => k.ToString()!).Order().ToArray();
        Check(englishKeys.Length > 0 && englishKeys.SequenceEqual(vietnameseKeys), "EN and VI string keys must match");
        Check(englishKeys.All(k => english[k] is string en && en.Trim() != "" && vietnamese[k] is string vi && vi.Trim() != ""),
            "Every string key must have text in both languages");
        Lang.Apply("en");
        Check(Lang.T("Nav.Live") == "Live" && Lang.T("missing.key") == "missing.key", "English strings load and missing keys fall back");
        Console.WriteLine("Queue guides, Arena, verified DUO, MVP, augment names, benchmarks, settings, languages and Classic presets passed.");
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
                "/riotclient/region-locale" => new { locale = "vi_VN" },
                "/lol-gameflow/v1/gameflow-phase" => "InProgress",
                "/lol-gameflow/v1/session" => new { gameData = new { gameId = 19, queue = new { id = Practice ? 3140 : Coop ? 890 : 1750 },
                    teamOne = members, playerChampionSelections = members } },
                "/lol-summoner/v1/current-summoner" => SwitchAccount ? members[1] : members[0],
                "/lol-ranked/v1/current-lp-change-notification" => new LpNotice(17, "RANKED_FLEX_SR", -14),
                "/lol-ranked/v1/notifications" => Notifications(),
                "/lol-match-history/v1/products/lol/current-summoner/matches" => new { games = new { games = new[] { RankedGame(), RankedGame() } } },
                "/lol-match-history/v1/games/17" => RankedGame(WrongParticipant ? 103 : 34),
                "/lol-match-history/v1/games/19" => new { gameId = 19, queueId = 1750, gameDuration = 1100, gameMode = "CHERRY",
                    participantIdentities = new[] { new { participantId = 2, player = Unrelated
                        ? new { puuid = members[1].puuid, gameName = "Other", tagLine = "ONE" }
                        : new { puuid = members[0].puuid, gameName = "Test Player", tagLine = "TAG" } } },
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
