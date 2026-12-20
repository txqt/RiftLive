using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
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
            if (!BitBlt(memory, 0, 0, width, height, screen, left, top, SRCCOPY)) throw new InvalidOperationException(Lang.T("AugmentReader.CaptureFailed"));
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

    public static Augment? Match(string text, string? frameRarity = null)
    {
        var value = Normalize(text);
        if (value.Length < 4) return null;
        // A name that appears whole is the strongest signal; two names fitting the same text means the read is unclear.
        var contained = Rank(value).Where(c => c.Normalized.Length >= 4 && value.Contains(c.Normalized)).ToArray();
        if (contained.Length > 0)
            return contained.Length == 1 || contained[0].Normalized.Length > contained[1].Normalized.Length ? contained[0].Augment : null;
        // Names that differ only by a classic OCR confusion are matched exactly, never scored.
        if (FoldedIndex.FirstOrDefault(pair => pair.Folded == Fold(value)).Augment is { } aliased) return aliased;
        var ranked = Rank(value);
        if (ranked.Length == 0) return null;
        // A close second name means the text could be either: only an exact read above is trusted,
        // unless the card's frame colour settles which of the close names it is.
        if (ranked.Length > 1 && ranked[1].Distance - ranked[0].Distance < Margin)
        {
            var close = ranked.Where(candidate => candidate.Distance - ranked[0].Distance < Margin).ToArray();
            var byRarity = frameRarity == null ? [] : close.Where(candidate => candidate.Augment.Rarity == frameRarity).ToArray();
            return byRarity.Length == 1 ? byRarity[0].Augment : null;
        }
        var best = ranked[0];
        var similarity = 1 - best.Distance / (double)Math.Max(1, Math.Max(value.Length, best.Normalized.Length));
        if (best.Normalized.All(char.IsAscii) && best.Normalized.Length < ShortAscii && similarity < ShortAsciiSimilarity) return null;
        return best.Distance <= (value.Length >= 8 ? 3 : value.Length >= 6 ? 2 : 1) ? best.Augment : null;
    }

    const int ShortAscii = 6, Margin = 2;
    const double ShortAsciiSimilarity = 0.9;

    sealed record Candidate(string Normalized, Augment Augment, int Distance);

    // One entry per spelling: the augment list repeats some names under different ids.
    static Candidate[] Rank(string value) => Index
        .DistinctBy(pair => pair.Normalized)
        .Select(pair => new Candidate(pair.Normalized, pair.Augment, Distance(value, pair.Normalized)))
        .OrderBy(candidate => candidate.Distance).ThenByDescending(candidate => candidate.Normalized.Length)
        .ToArray();

    // Character confusions Windows OCR makes inside a name; used only as an exact fallback, never in the score.
    static string Fold(string value) => value.Replace("rn", "m").Replace('0', 'o').Replace('1', 'l').Replace('5', 's').Replace('8', 'b');

    static readonly (string Folded, Augment Augment)[] FoldedIndex =
        Index.Select(pair => (Fold(pair.Normalized), pair.Augment)).DistinctBy(pair => pair.Item1).ToArray();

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
        if (width <= 0 || height <= 0) throw new InvalidOperationException(Lang.T("AugmentReader.NoSize"));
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

    // The offer cards' title strips, learned from one full-band read and reused after: a band that did not change is not OCRed again.
    public sealed class Titles
    {
        // One entry per window size and card count: the same layout comes back next match instead of being relearned.
        readonly Dictionary<string, Rect[]> known = [];
        // Layouts already tried since the last calibration change, so Alternate never ping-pongs between two of them.
        readonly HashSet<string> tried = [];
        Rect[] strips = [];
        long last = long.MinValue;

        public bool Calibrated => strips.Length > 0;
        public int Count => strips.Length;

        // Saved next to the preferences; a missing or broken file just means the next offer is located again.
        public static string FilePath => Path.Combine(Path.GetDirectoryName(Preferences.FilePath)!, "augment-calibration.json");

        static string Key(int bandWidth, int bandHeight, int count) => $"{bandWidth}x{bandHeight}x{count}";

        // Picks a known layout for this window size (an exact card count when given); false means scan the whole band.
        public bool Use(int bandWidth, int bandHeight, int count = 0)
        {
            var prefix = $"{bandWidth}x{bandHeight}x";
            strips = known.FirstOrDefault(pair => count > 0 ? pair.Key == Key(bandWidth, bandHeight, count) : pair.Key.StartsWith(prefix)).Value ?? [];
            tried.Clear();
            last = long.MinValue;
            return Calibrated;
        }

        // Another layout known for this size, tried before the calibration is dropped.
        public bool Alternate(int bandWidth, int bandHeight)
        {
            var prefix = $"{bandWidth}x{bandHeight}x";
            tried.Add(Signature(strips));
            var other = known.FirstOrDefault(pair => pair.Key.StartsWith(prefix) && !tried.Contains(Signature(pair.Value)));
            if (other.Value == null) return false;
            strips = other.Value;
            last = long.MinValue;
            return true;
        }

        // Learns the strips from a full-band reading; the reading's bounds are DIP, the band is physical pixels.
        public bool Calibrate(AugmentReading[] cards, double scale, int bandTop, int bandWidth, int bandHeight)
        {
            strips = cards.Select(card =>
            {
                double width = card.Bounds.Width * scale, height = card.Bounds.Height * scale;
                return Clamp(new Rect(card.Bounds.X * scale - width * 0.15, card.Bounds.Y * scale - bandTop - 4, width * 1.3, height + 8),
                    bandWidth, bandHeight);
            }).Where(strip => strip.Width >= 8 && strip.Height >= 8).ToArray();
            if (Calibrated) known[Key(bandWidth, bandHeight, strips.Length)] = strips;
            tried.Clear();
            last = long.MinValue;
            return Calibrated;
        }

        // The strips to read when the band changed since the last read; null when nothing changed.
        // `force` re-reads a settled band, so a bad read on a stable frame does not stick.
        public Rect[]? Fresh(BitmapSource band, bool force = false)
        {
            if (!Calibrated) return null;
            var hash = Fingerprint(band, strips);
            if (hash == last && !force) return null;
            last = hash;
            return strips;
        }

        public void Clear()
        {
            strips = [];
            tried.Clear();
            last = long.MinValue;
        }

        static string Signature(Rect[] value) => string.Join(";", value.Select(rect => $"{rect.X:0.##},{rect.Y:0.##},{rect.Width:0.##},{rect.Height:0.##}"));

        public void Save(string path)
        {
            var rows = known.ToDictionary(pair => pair.Key,
                pair => pair.Value.Select(strip => new[] { strip.X, strip.Y, strip.Width, strip.Height }).ToArray());
            File.WriteAllText(path, JsonSerializer.Serialize(rows));
        }

        // An unreadable file empties the layouts: the next offer is located by a full scan, nothing throws.
        public void Load(string path)
        {
            known.Clear();
            try
            {
                if (!File.Exists(path)) return;
                foreach (var (key, boxes) in JsonSerializer.Deserialize<Dictionary<string, double[][]>>(File.ReadAllText(path)) ?? [])
                    if (boxes.Select(box => new Rect(box[0], box[1], box[2], box[3])).ToArray() is { Length: > 0 } layout)
                        known[key] = layout;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or IndexOutOfRangeException)
            {
                known.Clear();
            }
        }

        // Cheap sampled hash over the strips: enough to tell two offer frames apart, without comparing every pixel.
        public static long Fingerprint(BitmapSource image, Rect[] strips)
        {
            int stride = image.PixelWidth * 4;
            var pixels = new byte[(int)((long)stride * image.PixelHeight)];
            image.CopyPixels(pixels, stride, 0);
            long hash = 17;
            foreach (var strip in strips)
            {
                var area = Clamp(strip, image.PixelWidth, image.PixelHeight);
                for (int y = (int)area.Top; y < area.Bottom; y += 3)
                    for (int x = (int)area.Left; x < area.Right; x += 3)
                    {
                        int i = y * stride + x * 4;
                        hash = unchecked(hash * 31 + pixels[i] + pixels[i + 1] * 3 + pixels[i + 2] * 7);
                    }
            }
            return hash;
        }
    }

    public static Rect Clamp(Rect rect, int width, int height)
    {
        double left = Math.Max(0, Math.Min(rect.Left, width)), top = Math.Max(0, Math.Min(rect.Top, height));
        return new Rect(left, top, Math.Max(0, Math.Min(rect.Right, width) - left), Math.Max(0, Math.Min(rect.Bottom, height) - top));
    }

    // Paints over the regions the overlay itself draws, so the OCR cannot read our own badges.
    public static BitmapSource Mask(BitmapSource image, IEnumerable<Rect> regions)
    {
        var bgra = image.Format == PixelFormats.Bgra32 ? image : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        int stride = bgra.PixelWidth * 4;
        var pixels = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(pixels, stride, 0);
        foreach (var region in regions)
        {
            var area = Clamp(region, bgra.PixelWidth, bgra.PixelHeight);
            for (int y = (int)area.Top; y < area.Bottom; y++)
                for (int x = (int)area.Left; x < area.Right; x++)
                {
                    int i = y * stride + x * 4;
                    pixels[i] = pixels[i + 1] = pixels[i + 2] = 0;
                    pixels[i + 3] = 255;
                }
        }
        var masked = BitmapSource.Create(bgra.PixelWidth, bgra.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        masked.Freeze();
        return masked;
    }

    // The rarity the card's border is drawn in: silver and gold have distinct hues, anything else is unknown.
    public static string? FrameRarity(BitmapSource image, Rect card)
    {
        var area = Clamp(card, image.PixelWidth, image.PixelHeight);
        if (area.Width < 10 || area.Height < 10) return null;
        int stride = image.PixelWidth * 4;
        var pixels = new byte[stride * image.PixelHeight];
        image.CopyPixels(pixels, stride, 0);
        int inset = Math.Max(2, (int)(area.Width * 0.02));
        int silver = 0, gold = 0, samples = 0;
        // The vertical edges carry the frame colour; sample both sides top to bottom.
        foreach (int x in new[] { (int)area.Left + inset, (int)area.Right - inset - 1 })
            for (int y = (int)area.Top + inset; y < area.Bottom - inset; y += 2)
            {
                int i = y * stride + x * 4;
                int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                int low = Math.Min(r, Math.Min(g, b)), high = Math.Max(r, Math.Max(g, b));
                samples++;
                if (low >= 96 && high <= 210 && high - low <= 12) silver++;
                else if (r >= 130 && b >= 65 && r - g >= 18 && g - b >= 14 && r - b >= 40) gold++;
            }
        if (samples == 0) return null;
        if (silver >= samples * 0.9) return "Silver";
        if (gold >= samples * 0.9) return "Gold";
        return null;
    }

    // Reads only the calibrated title strips: one OCR pass per strip instead of the whole band.
    public static async Task<AugmentReading[]> ReadTitles(BitmapSource band, Rect[] strips, double scale, CancellationToken token,
        double yOffset = 0, double upscale = 3)
    {
        var readings = new List<AugmentReading>();
        // Cards sit side by side, so the title centres give the card width; the frame is sampled at its edges.
        var centers = strips.Select(strip => strip.X + strip.Width / 2).OrderBy(x => x).ToArray();
        double cardWidth = centers.Length > 1 ? (centers[^1] - centers[0]) / (centers.Length - 1) * 0.9
            : strips.Length == 1 ? strips[0].Width * 2 : 0;
        foreach (var strip in strips)
        {
            var area = Clamp(strip, band.PixelWidth, band.PixelHeight);
            if (area.Width < 4 || area.Height < 4) continue;
            var rarity = cardWidth > 0
                ? FrameRarity(band, new Rect(area.X + area.Width / 2 - cardWidth / 2, area.Y, cardWidth, area.Height))
                : null;
            var cropped = new CroppedBitmap(band, new Int32Rect((int)area.X, (int)area.Y, (int)area.Width, (int)area.Height));
            var scaled = new TransformedBitmap(cropped, new ScaleTransform(upscale, upscale));
            foreach (var line in await Lines(scaled, scale * upscale, token))
            {
                if (Match(line.Text, rarity) is not { Id: > 0 } augment) continue;
                readings.Add(new AugmentReading(augment,
                    new Rect(area.X / scale + line.Bounds.X, area.Y / scale + yOffset + line.Bounds.Y, line.Bounds.Width, line.Bounds.Height)));
            }
        }
        return SameRow(readings.GroupBy(reading => reading.Augment.Id).Select(group => group.First()).ToArray());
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
        var engine = Engine() ?? throw new InvalidOperationException(Lang.T("AugmentReader.NoOcr"));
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
