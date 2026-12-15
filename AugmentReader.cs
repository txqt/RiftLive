using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using System.Runtime.InteropServices.WindowsRuntime;

namespace RiftLive;

public record AugmentReading(Augment Augment, Rect Bounds);

// Reads the augment cards with Windows OCR from a screenshot of the game window.
// The screenshot is kept in memory only; nothing is written to disk or sent anywhere.
public static class AugmentReader
{
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dst, int x, int y, int width, int height, IntPtr src, int sx, int sy, int rop);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);

    const int SRCCOPY = 0x00CC0020;

    static readonly (string Normalized, Augment Augment)[] Index =
        Augment.All.SelectMany(a => a.Names.Select(name => (Normalize(name), a))).ToArray();

    public static BitmapSource Capture(int left, int top, int width, int height)
    {
        var screen = GetDC(IntPtr.Zero);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, width, height);
        var previous = SelectObject(memory, bitmap);
        try
        {
            if (!BitBlt(memory, 0, 0, width, height, screen, left, top, SRCCOPY)) throw new InvalidOperationException("Screen capture failed.");
            var source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            int stride = width * 4;
            var pixels = new byte[stride * height];
            source.CopyPixels(pixels, stride, 0);
            var copy = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            copy.Freeze();
            return copy;
        }
        finally
        {
            SelectObject(memory, previous);
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    static SoftwareBitmap ToSoftwareBitmap(BitmapSource image)
    {
        int stride = image.PixelWidth * 4;
        var pixels = new byte[stride * image.PixelHeight];
        var bgra = image.Format == PixelFormats.Bgra32 ? image :
            new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        bgra.CopyPixels(pixels, stride, 0);
        return SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8,
            image.PixelWidth, image.PixelHeight, BitmapAlphaMode.Ignore);
    }

    public static string Normalize(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                builder.Append(c is 'đ' or 'Đ' ? 'd' : c);
        return new string(builder.ToString().ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
    }

    public static Augment? Match(string text)
    {
        var value = Normalize(text);
        if (value.Length < 4) return null;
        foreach (var (normalized, augment) in Index)
            if (normalized.Length >= 4 && value.Contains(normalized)) return augment;
        var (best, distance) = Nearest(text);
        return best != null && distance <= (value.Length >= 8 ? 3 : value.Length >= 6 ? 2 : 1) ? best : null;
    }

    static int Distance(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) previous[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (int j = 1; j <= b.Length; j++)
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (previous, current) = (current, previous);
        }
        return previous[b.Length];
    }

    // Vietnamese reads English fine too, and the client may show Vietnamese augment names.
    static OcrEngine? Engine() => OcrEngine.AvailableRecognizerLanguages
        .FirstOrDefault(l => l.LanguageTag.StartsWith("vi", StringComparison.OrdinalIgnoreCase)) is { } vietnamese
        ? OcrEngine.TryCreateFromLanguage(vietnamese)
        : OcrEngine.TryCreateFromUserProfileLanguages() ?? OcrEngine.TryCreateFromLanguage(new Language("en-US"));

    // Bounds are relative to the captured image, in device-independent units.
    public static async Task<AugmentReading[]> Read(int left, int top, int width, int height, double scale, CancellationToken token)
    {
        if (width <= 0 || height <= 0) throw new InvalidOperationException("The game window has no size.");
        return await Recognize(Capture(left, top, width, height), scale, token);
    }

    // The offer cards' titles sit around the middle of the game window; a narrower band OCRs much faster.
    public const double BandTop = 0.30, BandHeight = 0.26;

    public static async Task<AugmentReading[]> Recognize(BitmapSource image, double scale, CancellationToken token)
    {
        int bandTop = (int)(image.PixelHeight * BandTop);
        int bandHeight = (int)(image.PixelHeight * BandHeight);
        var band = new CroppedBitmap(image, new Int32Rect(0, bandTop, image.PixelWidth, bandHeight));
        return await ReadCards(band, scale, token, bandTop / scale);
    }

    // Reads card names from a band already cropped to the offer area, upscaled so Windows OCR can read the text.
    // Bounds are device-independent units relative to the full game window; yOffset is the band top in those units.
    public static async Task<AugmentReading[]> ReadCards(BitmapSource band, double scale, CancellationToken token, double yOffset = 0, double upscale = 3)
    {
        // Read the size before the await: the band bitmap belongs to this thread.
        double bandWidth = band.PixelWidth;
        var scaled = new TransformedBitmap(band, new ScaleTransform(upscale, upscale));
        var lines = await Lines(scaled, scale * upscale, token);
        return lines
            .Where(line => line.Bounds.Height >= 14 && line.Bounds.X >= 0.12 * bandWidth / scale
                && line.Bounds.X <= 0.88 * bandWidth / scale)
            .Select(line => (Text: line.Text, Bounds: new Rect(line.Bounds.X, line.Bounds.Y + yOffset, line.Bounds.Width, line.Bounds.Height)))
            .Select(line => (Augment: Match(line.Text), line.Bounds))
            .Where(line => line.Augment != null && line.Augment.Id > 0)
            .GroupBy(line => line.Augment!.Id)
            .Select(group => new AugmentReading(group.First().Augment!, group.First().Bounds))
            .ToArray() is var cards ? SameRow(cards) : [];
    }

    public static async Task<(string Text, Rect Bounds)[]> Lines(BitmapSource image, double scale, CancellationToken token)
    {
        var engine = Engine() ?? throw new InvalidOperationException("Windows OCR is unavailable.");
        var software = ToSoftwareBitmap(image);
        var result = await engine.RecognizeAsync(software).AsTask(token).ConfigureAwait(false);
        var lines = new List<(string, Rect)>();
        foreach (var line in result.Lines)
        {
            if (line.Words.Count == 0) continue;
            double x1 = line.Words.Min(w => w.BoundingRect.X), y1 = line.Words.Min(w => w.BoundingRect.Y);
            double x2 = line.Words.Max(w => w.BoundingRect.X + w.BoundingRect.Width),
                y2 = line.Words.Max(w => w.BoundingRect.Y + w.BoundingRect.Height);
            lines.Add((line.Text, new Rect(x1 / scale, y1 / scale, (x2 - x1) / scale, (y2 - y1) / scale)));
        }
        return lines.ToArray();
    }

    // Card names share one row; OCR can match stray text during card animations.
    public static AugmentReading[] SameRow(AugmentReading[] readings)
    {
        if (readings.Length <= 1) return readings;
        var sorted = readings.OrderBy(r => r.Bounds.Y).ToArray();
        var best = new List<AugmentReading>();
        var current = new List<AugmentReading> { sorted[0] };
        foreach (var reading in sorted.Skip(1))
        {
            if (reading.Bounds.Y - current[^1].Bounds.Y <= 12) current.Add(reading);
            else
            {
                if (current.Count > best.Count) best = current;
                current = [reading];
            }
        }
        if (current.Count > best.Count) best = current;
        return best.ToArray();
    }

    public static (Augment? Augment, int Distance) Nearest(string text)
    {
        var value = Normalize(text);
        Augment? best = null;
        int bestDistance = int.MaxValue;
        foreach (var (normalized, augment) in Index)
        {
            if (normalized.Length == 0) continue;
            int distance = Distance(value, normalized);
            if (distance < bestDistance) { bestDistance = distance; best = augment; }
        }
        return (best, bestDistance);
    }}
