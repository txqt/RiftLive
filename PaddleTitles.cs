using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.ML.OnnxRuntime;

namespace RiftLive;

// Detect text inside card regions, then recognize the title crops as a batch.
public static class PaddleTitles
{
    const int Height = 48;
    static readonly Lazy<(InferenceSession Session, string[] Alphabet)> Model = new(() =>
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "OcrModel");
        var letters = File.ReadAllLines(Path.Combine(folder, "latin.txt"));
        using var options = new SessionOptions { IntraOpNumThreads = 2, InterOpNumThreads = 1 };
        return (new InferenceSession(Path.Combine(folder, "latin_PP-OCRv5_mobile_rec.onnx"), options), ["", .. letters, " "]);
    });

    static readonly Lazy<InferenceSession> Detector = new(() =>
    {
        using var options = new SessionOptions { IntraOpNumThreads = 2, InterOpNumThreads = 1 };
        return new InferenceSession(Path.Combine(AppContext.BaseDirectory, "OcrModel", "PP-OCRv5_mobile_det.onnx"), options);
    });

    public static string? Failure { get; private set; }

    public static AugmentReading[] Read(BitmapSource band, Rect[]? strips, double scale, double yOffset, CancellationToken token, out int slots)
    {
        slots = strips?.Length ?? 0;
        if (Failure != null) return [];
        token.ThrowIfCancellationRequested();
        try
        {
            // GDI screenshots can have a zero alpha channel; never premultiply their text away.
            var image = band.Format == PixelFormats.Bgr32 ? band : new FormatConvertedBitmap(band, PixelFormats.Bgr32, null, 0);
            var regions = strips ?? Locate(image);
            slots = regions.Length;
            if (slots == 0) return [];
            var boxes = Detect(image, regions, token).Where(r => !r.IsEmpty).ToArray();
            if (boxes.Length == 0) return [];
            var names = Recognize(image, boxes, token);
            var cards = new List<AugmentReading>();
            for (int i = 0; i < boxes.Length; i++)
            {
                if (AugmentReader.Match(names[i]) is not { Id: > 0 } augment) continue;
                var box = boxes[i];
                cards.Add(new(augment, new Rect(box.X / scale, box.Y / scale + yOffset, box.Width / scale, box.Height / scale)));
            }
            return cards.DistinctBy(c => c.Augment.Id).ToArray();
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or IOException or InvalidDataException or UnauthorizedAccessException or
            TypeInitializationException or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            Failure = ex.GetBaseException().Message;
            return [];
        }
    }

    static Rect[] Locate(BitmapSource image)
    {
        double width = image.PixelWidth, height = image.PixelHeight / AugmentReader.BandHeight;
        // Check title centers before inference. The two pitches cover compact and wide layouts.
        var candidates = from count in new[] { 3, 4 }
                         from pitch in new[] { 0.2, 0.1855 }
                         let slots = Enumerable.Range(0, count).Select(i => new Rect(
                             width * (0.5 + (i - (count - 1) / 2.0 - 0.43) * pitch), height * 0.065,
                             width * pitch * 0.86, height * 0.075)).ToArray()
                         let boxes = slots.Select(slot => Ink(image, slot)).ToArray()
                         let active = boxes.Count(box => !box.IsEmpty)
                         where active >= 2
                         orderby active descending
                         select slots;
        return candidates.FirstOrDefault() ?? [];
    }

    [ThreadStatic] static byte[]? scratch;

    internal static Rect Ink(BitmapSource image, Rect slot)
    {
        var area = AugmentReader.Clamp(slot, image.PixelWidth, image.PixelHeight);
        int w = (int)area.Width, h = (int)area.Height;
        if (w < 8 || h < 8) return Rect.Empty;
        if (scratch == null || scratch.Length < w * h * 4) scratch = new byte[w * h * 4];
        var pixels = scratch;
        image.CopyPixels(new Int32Rect((int)area.X, (int)area.Y, w, h), pixels, w * 4, 0);
        int left = w, right = 0, top = h, bottom = 0, bright = 0, dark = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int p = (y * w + x) * 4;
                int light = (pixels[p] + pixels[p + 1] * 2 + pixels[p + 2]) / 4;
                if (light < 105) dark++;
                if (light < 170) continue;
                bright++;
                left = Math.Min(left, x); right = Math.Max(right, x);
                top = Math.Min(top, y); bottom = Math.Max(bottom, y);
            }
        if (bright < w * h * 0.004 || dark < w * h * 0.65 || bottom - top < 6 ||
            Math.Abs(left + right - w) > w * 0.34) return Rect.Empty;
        return AugmentReader.Clamp(new Rect((int)area.X + left - 4, (int)area.Y + top - 3,
            right - left + 9, bottom - top + 7), image.PixelWidth, image.PixelHeight);
    }

    // Stack one strip per row. A DB probability map locates text inside each known slot;
    // the outer geometry keeps fragments from the next slot out of recognition.
    public static Rect[] Detect(BitmapSource image, Rect[] regions, CancellationToken token)
    {
        const int width = 320, row = 64;
        int height = row * regions.Length;
        var session = Detector.Value;
        var input = new float[3 * width * height];
        ReadOnlySpan<float> mean = [.485f, .456f, .406f], std = [.229f, .224f, .225f];
        var pixels = new byte[width * row * 4];
        var boxes = new Rect[regions.Length];
        for (int i = 0; i < regions.Length; i++)
        {
            var area = boxes[i] = AugmentReader.Clamp(regions[i], image.PixelWidth, image.PixelHeight);
            if (area.Width < 8 || area.Height < 8) { boxes[i] = Rect.Empty; continue; }
            var crop = new CroppedBitmap(image, new Int32Rect((int)area.X, (int)area.Y, (int)area.Width, (int)area.Height));
            var resized = new TransformedBitmap(crop, new ScaleTransform((double)width / crop.PixelWidth, (double)row / crop.PixelHeight));
            resized.CopyPixels(pixels, width * 4, 0);
            for (int p = 0; p < width * row; p++)
                for (int c = 0; c < 3; c++)
                    input[(c * height + i * row) * width + p] = (pixels[p * 4 + c] / 255f - mean[c]) / std[c];
        }
        token.ThrowIfCancellationRequested();
        using var tensor = OrtValue.CreateTensorValueFromMemory(input, [1, 3, height, width]);
        using var options = new RunOptions();
        using var results = session.Run(options, session.InputNames, [tensor], session.OutputNames);
        var map = results[0].GetTensorDataAsSpan<float>();
        if (map.Length != width * height) throw new InvalidDataException("Unexpected PaddleOCR detection map");
        for (int i = 0; i < boxes.Length; i++)
        {
            var area = boxes[i];
            if (area.IsEmpty) continue;
            int l = width, r = 0, t = row, b = 0, hits = 0;
            for (int y = 1; y < row - 1; y++)
                for (int x = 0; x < width; x++)
                    if (map[(i * row + y) * width + x] >= .6f)
                    {
                        l = Math.Min(l, x); r = Math.Max(r, x);
                        t = Math.Min(t, y); b = Math.Max(b, y);
                        hits++;
                    }
            // Expand the detector's inner text mask to include accents and punctuation.
            if (hits >= 24)
            {
                double padding = Math.Max(8, b - t);
                var text = new Rect(area.X + (l - padding) * area.Width / width,
                    area.Y + (t - padding) * area.Height / row,
                    (r - l + 2 * padding) * area.Width / width, (b - t + 2 * padding) * area.Height / row);
                area.Intersect(text);
            }
            boxes[i] = Ink(image, area);
        }
        return boxes;
    }

    static string[] Recognize(BitmapSource image, Rect[] boxes, CancellationToken token)
    {
        var (session, alphabet) = Model.Value;
        int width = Math.Clamp((int)Math.Ceiling(boxes.Max(b => b.Width / b.Height) * Height / 32) * 32, 320, 960);
        int plane = width * Height;
        var input = new float[boxes.Length * 3 * plane];
        for (int i = 0; i < boxes.Length; i++)
        {
            var b = boxes[i];
            var crop = new CroppedBitmap(image, new Int32Rect((int)b.X, (int)b.Y, (int)b.Width, (int)b.Height));
            double ratio = Height / b.Height;
            var resized = new TransformedBitmap(crop, new ScaleTransform(Math.Min(ratio, width / b.Width), ratio));
            int w = resized.PixelWidth;
            var pixels = new byte[w * resized.PixelHeight * 4];
            resized.CopyPixels(pixels, w * 4, 0);
            // PP-OCR expects planar BGR normalized to [-1,1], with right padding at zero.
            for (int y = 0; y < Math.Min(Height, resized.PixelHeight); y++)
                for (int x = 0; x < Math.Min(w, width); x++)
                    for (int c = 0; c < 3; c++)
                        input[(i * 3 + c) * plane + y * width + x] = pixels[(y * w + x) * 4 + c] / 127.5f - 1;
        }
        token.ThrowIfCancellationRequested();
        using var tensor = OrtValue.CreateTensorValueFromMemory(input, [boxes.Length, 3, Height, width]);
        using var options = new RunOptions();
        using var results = session.Run(options, session.InputNames, [tensor], session.OutputNames);
        var output = results[0];
        var shape = output.GetTensorTypeAndShape().Shape;
        if (shape.Length != 3 || shape[0] != boxes.Length || shape[2] != alphabet.Length)
            throw new InvalidDataException("PaddleOCR model and alphabet do not match");
        var data = output.GetTensorDataAsSpan<float>();
        var names = new string[boxes.Length];
        int steps = (int)shape[1];
        for (int i = 0; i < names.Length; i++)
        {
            var name = new StringBuilder();
            int last = 0, count = 0;
            float confidence = 0;
            for (int t = 0; t < steps; t++)
            {
                var scores = data.Slice((i * steps + t) * alphabet.Length, alphabet.Length);
                int best = 0;
                for (int c = 1; c < scores.Length; c++) if (scores[c] > scores[best]) best = c;
                // CTC collapses adjacent repeats; a blank separates doubled letters.
                if (best != 0 && best != last)
                {
                    name.Append(alphabet[best]);
                    confidence += scores[best];
                    count++;
                }
                last = best;
            }
            names[i] = count > 0 && confidence / count >= 0.65f ? name.ToString() : "";
        }
        return names;
    }
}
