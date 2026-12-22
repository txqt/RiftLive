using System.Numerics;
using System.Windows;
using System.Windows.Media.Imaging;

namespace RiftLive;

// The watcher captures two short horizontal strips, not the player's whole desktop.
public sealed record OfferLayout(Rect[] Titles, int Buttons, int Muted, int Frames)
{
    public const double ButtonTop = 0.625, ButtonHeight = 0.125;

    public static OfferLayout? Detect(BitmapSource band, BitmapSource buttons, int height)
    {
        int width = band.PixelWidth;
        if (width < 320 || height < 200 || buttons.PixelWidth != width) return null;
        var candidates = new List<(double Score, OfferLayout Layout)>();
        foreach (var (count, pitch, legacy) in new[] { (4, .20, false), (3, .20, false), (3, .1855, true), (4, .1855, false) })
        {
            double card = width * (pitch == .20 ? .174 : .168);
            int visible = 0, muted = 0, frames = 0, active = 0;
            double alignment = 0;
            Rect[] titles = new Rect[count];
            for (int i = 0; i < count; i++)
            {
                double center = width * (.5 + (i - (count - 1) / 2.0) * pitch);
                var button = new Rect(center + (legacy ? .06 : -.13) * card, (legacy ? .005 : .07) * height,
                    card * (legacy ? .34 : .29), height * (legacy ? .045 : .05));
                var state = Button(buttons, button, !legacy);
                if (state > 0) visible++;
                if (state == 2) muted++;
                var title = titles[i] = new Rect(center - card * .48, height * .065, card * .96, height * .075);
                var ink = PaddleTitles.Ink(band, title);
                if (!ink.IsEmpty)
                {
                    active++;
                    alignment += 1 - Math.Abs(ink.X + ink.Width / 2 - center) / card;
                }
                if (Edge(band, center - card / 2, card, height) && Edge(band, center + card * .41, card, height)) frames++;
            }
            // One readable slot can survive a reroll or a tooltip. Never open on bright text alone.
            if (visible < 2 || active == 0 || (active < 2 && frames < 2)) continue;
            candidates.Add((frames * 2 + alignment + visible * .5, new(titles, visible, muted, frames)));
        }
        return candidates.OrderByDescending(c => c.Score).FirstOrDefault().Layout;
    }

    [ThreadStatic] static byte[]? buffer;
    static byte[] Pixels(BitmapSource image, int x, int y, int w, int h)
    {
        if (buffer == null || buffer.Length < w * h * 4) buffer = new byte[w * h * 4];
        image.CopyPixels(new Int32Rect(x, y, w, h), buffer, w * 4, 0);
        return buffer;
    }

    static bool Edge(BitmapSource band, double left, double card, int height)
    {
        int w = (int)(card * .09), h = (int)(height * .06);
        var pixels = Pixels(band, (int)left, 0, w, h);
        for (int x = 0; x < w; x++)
        {
            int hits = 0;
            for (int y = 0; y < h; y++)
            {
                int offset = (y * w + x) * 4;
                if (pixels[offset] >= 75 && pixels[offset + 1] >= 95 && pixels[offset + 2] >= 110) hits++;
            }
            if (hits >= h * .8) return true;
        }
        return false;
    }

    // 0 absent, 1 lit, 2 spent (only the straight top edge contrasts with the dark interior).
    static int Button(BitmapSource buttons, Rect rect, bool modern)
    {
        int w = (int)rect.Width, h = (int)rect.Height;
        var pixels = Pixels(buttons, (int)rect.X, (int)rect.Y, w, h);
        int hits = 0, interiorRows = 0;
        double edge = 0, interior = 0;
        for (int y = 0; y < h; y++)
        {
            double sum = 0;
            for (int x = 0; x < w; x++)
            {
                int p = (y * w + x) * 4;
                int b = pixels[p], g = pixels[p + 1], r = pixels[p + 2];
                int max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
                if (max is >= 65 and <= 190 && max - min <= 60 || r >= 100 && g is >= 70 and <= 190 && b <= 135 ||
                    g >= 105 && b >= 105 && r <= 120 || max >= 145 && min >= 105 && max - min <= 85) hits++;
                if (x >= w / 4 && x < w - w / 4) sum += r + g + b;
            }
            double light = sum / (3 * (w - 2 * (w / 4)));
            if (y >= h * .05 && y < h * .32) edge = Math.Max(edge, light);
            if (y >= h * .35 && y < h * .73) { interior += light; interiorRows++; }
        }
        if (hits >= w * h * .08) return 1;
        return modern && edge - interior / interiorRows >= 7 ? 2 : 0;
    }

    // Compare the lettering, not every change in scenery behind the card.
    public static (ulong Left, ulong Right) Fingerprint(BitmapSource image, Rect title)
    {
        int w = (int)title.Width, h = (int)title.Height;
        var pixels = Pixels(image, (int)title.X, (int)title.Y, w, h);
        ulong left = 0, right = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int p = (y * w + x) * 4;
                if (pixels[p] + pixels[p + 1] * 2 + pixels[p + 2] < 680) continue;
                int col = x * 16 / w, row = y * 8 / h;
                ulong bit = 1UL << (row * 8 + col % 8);
                if (col < 8) left |= bit; else right |= bit;
            }
        return (left, right);
    }

    public static bool Changed((ulong Left, ulong Right) before, (ulong Left, ulong Right) after) =>
        BitOperations.PopCount(before.Left ^ after.Left) + BitOperations.PopCount(before.Right ^ after.Right) >= 4;
}
