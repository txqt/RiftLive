using System.IO;
using System.Net.Http;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RiftLive;

// Downloads augment icons once and keeps them frozen for reuse, so hovering a chip shows its card immediately.
// The bytes are fetched with HttpClient: WPF's own BitmapImage download needs a dispatcher on the calling thread.
public static class Icons
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    static readonly Dictionary<string, ImageSource> Cache = [];

    public static ImageSource? Get(string? url)
    {
        if (url == null) return null;
        lock (Cache) return Cache.GetValueOrDefault(url);
    }

    public static void Preload(IEnumerable<string?> urls)
    {
        foreach (var url in urls.OfType<string>().Distinct())
        {
            lock (Cache) if (Cache.ContainsKey(url)) continue;
            _ = Task.Run(async () =>
            {
                try
                {
                    var bytes = await Http.GetByteArrayAsync(url);
                    using var stream = new MemoryStream(bytes);
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.StreamSource = stream;
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.EndInit();
                    image.Freeze();
                    lock (Cache) Cache[url] = image;
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or UriFormatException or NotSupportedException)
                {
                    // Offline or a missing icon: the chip keeps its text.
                }
            });
        }
    }
}
