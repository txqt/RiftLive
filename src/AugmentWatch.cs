using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;

namespace RiftLive;

// Watches augment offers while the overlay can safely capture the game window.
// It only reads the screen (GDI capture of the offer band) and public augment data; it never touches the game process.
public sealed class AugmentWatch(Func<(int Left, int Top, int Width, int Height, double Scale)?> region, CancellationToken stop)
{
    // How often to read: fast while cards are on screen, slower when OCR is slow, so an idle match costs little CPU.
    public sealed class Pace(double min = 250, double max = 1200, double factor = 5)
    {
        int reads, full;
        double total;

        public double Interval(bool cards) => cards ? min : Math.Clamp(total / Math.Max(1, reads) * factor, min, max);

        public void Record(double milliseconds, bool wholeBand)
        {
            reads++;
            total += milliseconds;
            if (wholeBand) full++;
        }

        public string Summary() => $"this match: {reads} reads, {total / Math.Max(1, reads):0} ms average, {full} whole-band scans";

        public void Reset()
        {
            reads = 0;
            full = 0;
            total = 0;
        }
    }

    // OCR is noisy during card animations: one read shows a set, two empty reads hide it.
    public sealed class Debounce(int repeats = 1, int clears = 2)
    {
        string last = "", shown = "";
        AugmentReading[] displayed = [];
        int same;

        public bool Showing => shown != "";

        public AugmentReading[]? Feed(AugmentReading[] readings)
        {
            var ordered = readings.OrderBy(r => r.Bounds.X).ToArray();
            var key = string.Join(",", ordered.Select(r => r.Augment.Id));
            same = key == last ? same + 1 : 1;
            last = key;
            if (readings.Length == 0)
            {
                if (!Showing || same < clears) return null;
                shown = "";
                return [];
            }
            if (same < repeats || key == shown && ordered.Zip(displayed).All(pair =>
                Math.Abs(pair.First.Bounds.X + pair.First.Bounds.Width / 2 - pair.Second.Bounds.X - pair.Second.Bounds.Width / 2) < 24 &&
                Math.Abs(pair.First.Bounds.Y - pair.Second.Bounds.Y) < 16)) return null;
            displayed = ordered;
            shown = key;
            return ordered;
        }
    }

    // Keep a hit only while its own lettering is unchanged. A reroll cannot inherit the old grade.
    public sealed class Slots
    {
        Rect[] regions = [];
        (ulong Left, ulong Right)[] fingerprints = [];
        AugmentReading?[] hits = [];
        public AugmentReading[] Readings => hits.OfType<AugmentReading>().DistinctBy(r => r.Augment.Id).ToArray();

        public Rect[] Pending(BitmapSource band, Rect[] next, bool force)
        {
            if (!regions.SequenceEqual(next))
            {
                regions = next;
                hits = new AugmentReading?[next.Length];
                fingerprints = new (ulong, ulong)[next.Length];
            }
            var pending = new List<Rect>();
            for (int i = 0; i < next.Length; i++)
            {
                var now = OfferLayout.Fingerprint(band, next[i]);
                if (now == default || OfferLayout.Changed(fingerprints[i], now)) hits[i] = null;
                if (hits[i] == null || force)
                {
                    fingerprints[i] = now;
                    if (now != default) pending.Add(next[i]);
                }
            }
            return pending.ToArray();
        }

        public Rect[] RetryRegions(Rect[] saved)
        {
            if (saved.Length != regions.Length) return [];
            return saved.Where((s, i) => hits[i] == null && fingerprints[i] != default &&
                Math.Abs(s.X + s.Width / 2 - regions[i].X - regions[i].Width / 2) < regions[i].Width * .15).ToArray();
        }

        public void Merge(AugmentReading[] readings, double scale)
        {
            foreach (var reading in readings)
            {
                var center = (reading.Bounds.X + reading.Bounds.Width / 2) * scale;
                int slot = Array.FindIndex(regions, rect => center >= rect.Left && center <= rect.Right);
                if (slot >= 0) hits[slot] = reading;
            }
        }
    }

    readonly AugmentReader.Titles titles = new();
    volatile bool active;
    int generation;
    public int Generation => Volatile.Read(ref generation);
    public void Recheck() => Interlocked.Increment(ref generation);
    public bool Active
    {
        get => active;
        set
        {
            if (active == value) return;
            active = value;
            Interlocked.Increment(ref generation);
        }
    }
    public bool Debug { get; set; }
    public Func<Rect[]>? OwnRegions { get; set; }
    public Action<AugmentReading[], int>? Cards { get; set; }
    public Action<string>? Log { get; set; }

    public void Start()
    {
        titles.Load(AugmentReader.Titles.FilePath);
        _ = Task.Run(Loop);
    }

    void SaveTitles()
    {
        try { titles.Save(AugmentReader.Titles.FilePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log?.Invoke("watch: calibration not saved: " + ex.Message); }
    }

    async Task Loop()
    {
        var pace = new Pace();
        var cache = new Slots();
        var debounce = new Debounce();
        int seen = -1, absent = 0;
        (int Width, int Height, double Scale, int Count, double Left) layout = default;
        var recheck = DateTime.MinValue;
        double delay = 250;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(delay), stop);
                delay = 250;
                int revision = Generation;
                if (revision != seen)
                {
                    if (seen >= 0) Log?.Invoke("watch: " + pace.Summary());
                    pace.Reset();
                    layout = default;
                    cache = new();
                    debounce = new();
                    absent = 0;
                    seen = revision;
                }
                if (!Active || region() is not { } window || window.Width < 320 || window.Height < 200) continue;
                int top = (int)(window.Height * AugmentReader.BandTop), height = (int)(window.Height * AugmentReader.BandHeight);
                var band = AugmentReader.Capture(window.Left, window.Top + top, window.Width, height);
                var buttons = AugmentReader.Capture(window.Left, window.Top + (int)(window.Height * OfferLayout.ButtonTop),
                    window.Width, (int)(window.Height * OfferLayout.ButtonHeight));
                if (Debug) Save(band);
                if (OwnRegions?.Invoke() is { Length: > 0 } own)
                    band = AugmentReader.Mask(band, own.Select(r => new Rect(r.X * window.Scale, r.Y * window.Scale - top,
                        r.Width * window.Scale, r.Height * window.Scale)));
                var offer = OfferLayout.Detect(band, buttons, window.Height);
                if (offer == null)
                {
                    if (++absent == 2)
                    {
                        cache = new();
                        layout = default;
                        debounce = new();
                        Cards?.Invoke([], revision);
                    }
                    if (absent >= 2) delay = 450;
                    continue;
                }
                absent = 0;
                var current = (window.Width, window.Height, window.Scale, offer.Titles.Length, offer.Titles[0].Left);
                if (layout != current)
                {
                    layout = current;
                    cache = new();
                    titles.Use(window.Width, height, offer.Titles.Length);
                    recheck = DateTime.MinValue;
                    Log?.Invoke($"watch: slots={offer.Titles.Length} visible={offer.Buttons} muted={offer.Muted} frames={offer.Frames}");
                }
                bool check = DateTime.UtcNow >= recheck;
                var pending = cache.Pending(band, offer.Titles, check);
                if (pending.Length > 0)
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var upscale = Math.Clamp(2160.0 / window.Height, 1.5, 3);
                    var found = await AugmentReader.ReadTitles(band, pending, window.Scale, stop, top / window.Scale, upscale);
                    if (!Active || revision != Generation) continue;
                    cache.Merge(found, window.Scale);
                    if (found.Length < pending.Length && titles.Calibrated && check)
                    {
                        var missing = cache.RetryRegions(titles.Fresh(band, true)!);
                        if (missing.Length > 0) cache.Merge(await AugmentReader.ReadTitles(band, missing, window.Scale,
                            stop, top / window.Scale, upscale), window.Scale);
                    }
                    if (!Active || revision != Generation) continue;
                    pace.Record(clock.Elapsed.TotalMilliseconds, false);
                    if (check) recheck = DateTime.UtcNow.AddSeconds(5);
                    if (Debug) Log?.Invoke($"watch: slots read={pending.Length} hits={found.Length} ms={clock.ElapsedMilliseconds} paddle={PaddleTitles.Failure ?? "ok"}");
                }
                var readings = cache.Readings;
                if (readings.Length == offer.Titles.Length && !titles.Calibrated &&
                    titles.Calibrate(readings, window.Scale, top, band.PixelWidth, band.PixelHeight)) SaveTitles();
                if (debounce.Feed(readings) is { } cards) Cards?.Invoke(cards, revision);
                delay = pace.Interval(readings.Length > 0);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is InvalidOperationException or ExternalException or ArgumentException)
            {
                Log?.Invoke("watch failed: " + ex.Message);
                Cards?.Invoke([], seen);
                debounce = new();
                cache = new();
                delay = 1000;
            }
        }
    }

    void Save(BitmapSource image)
    {
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var file = File.Create(Path.Combine(Path.GetTempPath(), $"riftlive-watch-{DateTime.Now:HHmmss}.png"));
            encoder.Save(file);
        }
        catch (IOException) { }
    }
}
