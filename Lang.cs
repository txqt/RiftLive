using System.Windows;
using System.Windows.Controls;

namespace RiftLive;

// English and Vietnamese text lives in Strings.en.xaml / Strings.vi.xaml under shared keys.
// XAML uses {DynamicResource Key}; code uses Lang.T("Key").
public static class Lang
{
    public static string Current { get; private set; } = "en";
    public static bool Vietnamese => Current == "vi";
    public static System.Globalization.CultureInfo Culture => Vietnamese
        ? System.Globalization.CultureInfo.GetCultureInfo("vi-VN") : System.Globalization.CultureInfo.InvariantCulture;
    // Raised after the language changes, so text assigned from code can be refreshed too.
    public static event Action? Changed;

    public static void Apply(string? language)
    {
        var target = language == "vi" ? "vi" : "en";
        if (target == Current && Application.Current.Resources.MergedDictionaries.Any(d => d.Source?.OriginalString.Contains($"Strings.{target}") == true))
            return;
        Current = target;
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        for (int i = dictionaries.Count - 1; i >= 0; i--)
            if (dictionaries[i].Source?.OriginalString.Contains("Strings.") == true) dictionaries.RemoveAt(i);
        dictionaries.Add(new ResourceDictionary { Source = new Uri($"/RiftLive;component/Strings.{target}.xaml", UriKind.Relative) });
        Changed?.Invoke();
    }

    public static string T(string key, params object[] args)
    {
        var text = Application.Current?.TryFindResource(key) as string ?? key;
        return args.Length == 0 ? text : string.Format(text, args);
    }

    // ComboBox entry whose visible text follows the language; Tag keeps the stable value the code compares.
    public static ComboBoxItem Item(string key, string? tag = null)
    {
        var item = new ComboBoxItem { Tag = tag ?? key };
        item.SetResourceReference(ContentControl.ContentProperty, key);
        return item;
    }
}
