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
            SaveHint.Text = "Settings unavailable. Imports are off. Changing a setting will try to save again.";
        }
        PopupSetting.IsChecked = config.Popup;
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
        void Save(object sender, System.Windows.RoutedEventArgs e)
        {
            Draft.Flash = FlashSlot.SelectedIndex;
            Draft.Strategy = BuildStrategy.SelectedIndex;
            try
            {
                new Preferences(PopupSetting.IsChecked == true, Draft.FocusEnabled, Draft.AutoItems.IsChecked == true,
                    Draft.AutoRunes.IsChecked == true, Draft.AutoSpells.IsChecked == true, Draft.Flash, Draft.Strategy,
                    CardStats.IsChecked == true, CardItems.IsChecked == true, CardAugments.IsChecked == true, FocusOnLock.IsChecked == true).Save(path);
                SaveHint.Text = "Saved for all accounts on this PC. Pro items fall back to recommended if unavailable.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SaveHint.Text = "Not saved. Changes apply only this session. Check folder permissions before restarting.";
                System.Windows.MessageBox.Show("Preferences were not saved. Restarting may restore old import settings.", "Rift Live");
            }
        }
        foreach (var box in new[] { PopupSetting, FocusOnLock, Draft.FocusDraft, Draft.AutoItems, Draft.AutoRunes, Draft.AutoSpells,
            CardStats, CardItems, CardAugments })
        {
            box.Checked += Save;
            box.Unchecked += Save;
        }
        FlashSlot.SelectionChanged += Save;
        BuildStrategy.SelectionChanged += Save;
    }
}

public record Preferences(bool Popup = true, bool Focus = true, bool Items = false, bool Runes = false,
    bool Spells = false, int Flash = 0, int Build = 0, bool CardStats = true, bool CardItems = true, bool CardAugments = true, bool FocusOnLock = false)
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
