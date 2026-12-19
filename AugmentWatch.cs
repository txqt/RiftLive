using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;

namespace RiftLive;

// Watches the augment offer cards while the game window is in front.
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
        int same;

        public bool Showing => shown != "";

        public AugmentReading[]? Feed(AugmentReading[] readings)
        {
            var key = string.Join(",", readings.Select(r => r.Augment.Id).Order());
            same = key == last ? same + 1 : 1;
            last = key;
            if (readings.Length == 0)
            {
                if (!Showing || same < clears) return null;
                shown = "";
                return [];
            }
            if (key == shown || same < repeats) return null;
            shown = key;
            return readings;
        }
    }

    readonly Debounce debounce = new();
    readonly AugmentReader.Titles titles = new();
    int emptyReads;
    byte[] pixels = [];

    public bool Active { get; set; }
    public bool Debug { get; set; }
    // Regions the overlay draws over the game, in window DIP: masked out of the capture before OCR.
    public Func<IEnumerable<Rect>>? OwnRegions { get; set; }
    public Action<AugmentReading[]>? Cards { get; set; }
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
        var next = DateTime.MinValue;
        var recheck = DateTime.MinValue;
        int seenWidth = 0, seenHeight = 0;
        bool? logged = null;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var area = Active ? region() : null;
                if (logged != (area != null))
                {
                    if (logged == true)
                    {
                        Log?.Invoke("watch: " + pace.Summary());
                        pace.Reset();
                    }
                    logged = area != null;
                    Log?.Invoke("watch: " + (area != null ? "reading the game window"
                        : "idle (overlay off, game not focused, or not ARAM Mayhem)"));
                }
                if (area is not { } window)
                {
                    await Task.Delay(250, stop);
                    continue;
                }
                int bandTop = (int)(window.Height * AugmentReader.BandTop), bandHeight = (int)(window.Height * AugmentReader.BandHeight);
                if (window.Width <= 0 || bandHeight <= 0)
                {
                    await Task.Delay(250, stop);
                    continue;
                }
                // shortcut: OCR runs on a timer; the background animates, so frames never settle.
                // Upgrade to card-frame detection (warm cream border) if the 250 ms OCR cost shows up in a real match.
                if (DateTime.UtcNow < next)
                {
                    await Task.Delay(100, stop);
                    continue;
                }
                // A known layout for this window size is reused; a new size starts from a full scan.
                if (window.Width != seenWidth || bandHeight != seenHeight)
                {
                    seenWidth = window.Width;
                    seenHeight = bandHeight;
                    titles.Use(window.Width, bandHeight);
                    Log?.Invoke($"watch: calibration for {window.Width}x{bandHeight}: {(titles.Calibrated ? titles.Count + " cards" : "none, scanning the whole band")}");
                }
                var band = AugmentReader.Capture(window.Left, window.Top + bandTop, window.Width, bandHeight);
                var brightness = Brightness(band);
                double interval = 250;
                if (Debug) Save(band);
                if (brightness < 2) Log?.Invoke($"watch: black frame {window.Width}x{bandHeight} (exclusive fullscreen?)");
                else
                {
                    // Our own badges sit inside the band: paint them out before reading.
                    if (OwnRegions?.Invoke().ToArray() is { Length: > 0 } own)
                        band = AugmentReader.Mask(band, own.Select(rect => new Rect(rect.X, rect.Y - bandTop / window.Scale, rect.Width, rect.Height)));
                    // 2x at 1080p, more on smaller windows: the card titles are already large text.
                    var upscale = Math.Clamp(2160.0 / window.Height, 1.5, 3);
                    // Once the title strips are known, only a changed band (or a 5s recheck) is read again.
                    var strips = titles.Calibrated ? titles.Fresh(band, DateTime.UtcNow >= recheck) : null;
                    if (titles.Calibrated && strips == null) { }
                    else
                    {
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        var readings = strips == null
                            ? await AugmentReader.ReadCards(band, window.Scale, stop, bandTop / window.Scale, upscale)
                            : await AugmentReader.ReadTitles(band, strips, window.Scale, stop, bandTop / window.Scale, upscale);
                        clock.Stop();
                        pace.Record(clock.Elapsed.TotalMilliseconds, strips == null);
                        interval = pace.Interval(readings.Length > 0);
                        recheck = DateTime.UtcNow.AddSeconds(5);
                        Log?.Invoke($"watch: {readings.Length} cards (brightness {brightness:0}, {(strips == null ? "whole band" : "titles")})");
                        if (strips == null && readings.Length > 0)
                        {
                            titles.Calibrate(readings, window.Scale, bandTop, band.PixelWidth, band.PixelHeight);
                            SaveTitles();
                        }
                        if (strips != null && readings.Length == 0 && ++emptyReads >= 2)
                        {
                            emptyReads = 0;
                            if (titles.Alternate(window.Width, bandHeight)) Log?.Invoke("watch: trying another known card layout");
                            else
                            {
                                titles.Clear();
                                Log?.Invoke("watch: calibration dropped, next read scans the whole band");
                            }
                        }
                        else if (readings.Length > 0) emptyReads = 0;
                        if (debounce.Feed(readings) is { } cards) Cards?.Invoke(cards);
                    }
                }
                next = DateTime.UtcNow + TimeSpan.FromMilliseconds(interval);
                await Task.Delay(250, stop);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is InvalidOperationException or COMException or ExternalException)
            {
                Log?.Invoke("watch failed: " + ex.Message);
                await Task.Delay(1000, stop);
            }
        }
    }

    // Cheap brightness over sampled pixels: a black band means the screen capture cannot see the game.
    double Brightness(BitmapSource image)
    {
        int stride = image.PixelWidth * 4, size = stride * image.PixelHeight;
        if (pixels.Length != size) pixels = new byte[size];
        image.CopyPixels(pixels, stride, 0);
        long sum = 0;
        int count = 0;
        for (int i = 0; i + 2 < pixels.Length; i += 64)
        {
            sum += pixels[i] + pixels[i + 1] + pixels[i + 2];
            count += 3;
        }
        return count == 0 ? 0 : (double)sum / count;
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
