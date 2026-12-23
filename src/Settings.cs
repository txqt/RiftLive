using System.IO;
using System.Text.Json;

namespace RiftLive;

public partial class MainWindow
{
    void Configure(string? path)
    {
        if (path == null) return;
        Preferences config;
        try { config = Preferences.Load(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            config = new();
            SaveHint.Text = Lang.T("Settings.Unavailable");
        }
        PopupSetting.IsChecked = config.Popup;
        Lang.Apply(config.Language);
        LanguageSelect.SelectedIndex = Lang.Vietnamese ? 1 : 0;
        Draft.FocusDraft.IsChecked = config.Focus;
        FocusOnLock.IsChecked = config.FocusOnLock;
        Draft.AutoItems.IsChecked = config.Items;
        Draft.AutoRunes.IsChecked = config.Runes;
        Draft.AutoSpells.IsChecked = config.Spells;
        FlashSlot.SelectedIndex = Draft.Flash = config.Flash;
        BuildStrategy.SelectedIndex = Draft.Strategy = config.Build;
        CardStats.IsChecked = config.CardStats;
        CardItems.IsChecked = config.CardItems;
        CardAugments.IsChecked = config.CardAugments;
        OfferBadges.IsChecked = config.OfferBadges;
        OfferPanel.IsChecked = config.OfferPanel;
        AutoFilter.IsChecked = config.AutoFilter;
        overlay.Configure(config.OfferBadges, config.OfferPanel, config.AutoFilter);
        void Save(object sender, System.Windows.RoutedEventArgs e)
        {
            overlay.Configure(OfferBadges.IsChecked == true, OfferPanel.IsChecked == true, AutoFilter.IsChecked == true);
            Draft.Flash = FlashSlot.SelectedIndex;
            Draft.Strategy = BuildStrategy.SelectedIndex;
            try
            {
                new Preferences(PopupSetting.IsChecked == true, Draft.FocusEnabled, Draft.AutoItems.IsChecked == true,
                    Draft.AutoRunes.IsChecked == true, Draft.AutoSpells.IsChecked == true, Draft.Flash, Draft.Strategy,
                    CardStats.IsChecked == true, CardItems.IsChecked == true, CardAugments.IsChecked == true, FocusOnLock.IsChecked == true,
                    LanguageSelect.SelectedIndex == 1 ? "vi" : "en", OfferBadges.IsChecked == true,
                    OfferPanel.IsChecked == true, AutoFilter.IsChecked == true).Save(path);
                SaveHint.Text = Lang.T("Settings.SavedNow");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SaveHint.Text = Lang.T("Settings.NotSaved");
                System.Windows.MessageBox.Show(Lang.T("Settings.PreferencesLost"), "Rift Live");
            }
        }
        foreach (var box in new[] { PopupSetting, FocusOnLock, Draft.FocusDraft, Draft.AutoItems, Draft.AutoRunes, Draft.AutoSpells,
            CardStats, CardItems, CardAugments, OfferBadges, OfferPanel, AutoFilter })
        {
            box.Checked += Save;
            box.Unchecked += Save;
        }
        FlashSlot.SelectionChanged += Save;
        BuildStrategy.SelectionChanged += Save;
        LanguageSelect.SelectionChanged += (_, _) =>
        {
            Lang.Apply(LanguageSelect.SelectedIndex == 1 ? "vi" : "en");
            Save(null!, null!);
        };
    }
}

public record Preferences(bool Popup = true, bool Focus = true, bool Items = false, bool Runes = false,
    bool Spells = false, int Flash = 0, int Build = 0, bool CardStats = true, bool CardItems = true, bool CardAugments = true, bool FocusOnLock = false,
    string Language = "en", bool OfferBadges = true, bool OfferPanel = true, bool AutoFilter = true)
{
    public static string FilePath => Path.Combine(Path.GetDirectoryName(RiotSettings.KeyFile)!, "preferences.json");

    public static Preferences Load(string path)
    {
        if (!File.Exists(path)) return new();
        var value = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(path));
        return value is { Flash: >= 0 and <= 2, Build: >= 0 and <= 3 } ? value : throw new JsonException();
    }

    public void Save(string path)
    {
        var folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, Path.GetRandomFileName());
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}
