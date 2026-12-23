using System.Windows;
using System.Windows.Controls;

namespace RiftLive;

public partial class OfferPanel : UserControl
{
    int champion;
    MayhemAugment[] pool = [];
    Advice? advice;
    string language = "";
    int? manualRarity;
    string? offerRarity;

    public OfferPanel()
    {
        InitializeComponent();
        AugmentTab.Checked += (_, _) => Refresh();
        BuildTab.Checked += (_, _) => Refresh();
        Rarity.SelectionChanged += (_, _) => Refresh();
    }

    public void FilterOffer(AugmentReading[] readings)
    {
        var rarity = readings.FirstOrDefault()?.Augment.Rarity;
        if (rarity is not ("Silver" or "Gold" or "Prismatic") || readings.Any(r => r.Augment.Rarity != rarity))
            rarity = null;
        if (offerRarity == rarity) return;
        offerRarity = rarity;
        if (rarity != null)
        {
            manualRarity ??= Rarity.SelectedIndex;
            Rarity.SelectedValue = rarity;
        }
        else
        {
            Rarity.SelectedIndex = manualRarity ?? 0;
            manualRarity = null;
        }
    }

    public void Display(int id, MayhemAugment[] stats, Advice? build, bool interactive)
    {
        Shortcut.SetResourceReference(TextBlock.TextProperty, interactive ? "Overlay.Passive" : "Overlay.Interact");
        if (build?.Id != id) build = null;
        if (champion == id && pool == stats && advice == build && language == Lang.Current) return;
        champion = id;
        language = Lang.Current;
        pool = stats;
        advice = build;
        Champion.Text = Loadout.Champions.GetValueOrDefault(id)?.Name ?? "";
        Refresh();
    }

    void Refresh()
    {
        bool builds = BuildTab.IsChecked == true;
        var rarity = Rarity.SelectedValue as string;
        Rarity.Visibility = builds ? Visibility.Collapsed : Visibility.Visible;
        BuildList.ItemsSource = builds ? advice?.Rows.Where(r => r.Items.Length > 0).ToArray() : null;
        AugmentList.ItemsSource = builds ? null : pool.Where(row => string.IsNullOrEmpty(rarity) || row.Rarity == rarity)
            .Select(row => new
            {
                Title = row.Info?.Label ?? row.Name, row.Color,
                Grade = $"{row.Grade(pool)} {Math.Round(row.Score * 100)}",
                Stats = Lang.T("Mayhem.CardStats", MayhemAugment.Percent(row.WinRate), MayhemAugment.Percent(row.PickRate)),
                Details = $"{row.Info?.Label ?? row.Name} · {(row.FromAramgg ? "ARAMGG" : "RiftLive")}\n{row.Line}"
            }).ToArray();
        Empty.Visibility = BuildList.HasItems || AugmentList.HasItems ? Visibility.Collapsed : Visibility.Visible;
        Results.ScrollToTop();
    }
}
