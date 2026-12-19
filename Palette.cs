using System.Windows;
using System.Windows.Media;

namespace RiftLive;

// Every UI colour is a token in Palette.xaml: code asks by name, so editing that file changes the badge.
public static class Palette
{
    static readonly ResourceDictionary Map = new() { Source = new Uri("/RiftLive;component/Palette.xaml", UriKind.Relative) };

    public static SolidColorBrush Brush(string key)
    {
        if (Map[key] is not SolidColorBrush brush) return new SolidColorBrush(Colors.Transparent);
        if (!brush.IsFrozen && brush.CanFreeze) brush.Freeze();
        return brush;
    }

    public static Color Color(string key) => Brush(key).Color;

    public static string Hex(string key)
    {
        var color = Color(key);
        return $"#{color.R:X2}{color.G:X2}{color.B:X2}";
    }

    public static string Argb(string key, byte alpha)
    {
        var color = Color(key);
        return $"#{alpha:X2}{color.R:X2}{color.G:X2}{color.B:X2}";
    }
}
