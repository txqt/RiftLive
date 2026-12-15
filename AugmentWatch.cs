using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace RiftLive;

// Watches the augment offer cards while the game window is in front.
// It only reads the screen (GDI capture of the offer band) and public augment data; it never touches the game process.
public sealed class AugmentWatch(Func<(int Left, int Top, int Width, int Height, double Scale)?> region, CancellationToken stop)
{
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
    byte[] pixels = [];

    public bool Active { get; set; }
    public bool Debug { get; set; }
    public Action<AugmentReading[]>? Cards { get; set; }
    public Action<string>? Log { get; set; }

    public void Start() => _ = Task.Run(Loop);

    async Task Loop()
    {
        const int interval = 250;
        var next = DateTime.MinValue;
        bool? logged = null;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var area = Active ? region() : null;
                if (logged != (area != null))
                {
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
                var band = AugmentReader.Capture(window.Left, window.Top + bandTop, window.Width, bandHeight);
                var brightness = Brightness(band);
                if (Debug) Save(band);
                if (brightness < 2) Log?.Invoke($"watch: black frame {window.Width}x{bandHeight} (exclusive fullscreen?)");
                else
                {
                    // 2x at 1080p, more on smaller windows: the card titles are already large text.
                    var upscale = Math.Clamp(2160.0 / window.Height, 1.5, 3);
                    var readings = await AugmentReader.ReadCards(band, window.Scale, stop, bandTop / window.Scale, upscale);
                    Log?.Invoke($"watch: {readings.Length} cards (brightness {brightness:0})");
                    if (debounce.Feed(readings) is { } cards) Cards?.Invoke(cards);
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
