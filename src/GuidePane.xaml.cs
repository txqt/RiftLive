using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RiftLive;

public record Section(string Title, string Body);
public record GuideEntry(string Id, string Kind, string Name, string Summary, Section[] Details,
    int[]? Sprite = null, string? Tree = null, int Row = 0, bool Buy = false)
{
    public string Initial => Kind == "Runes" ? "" : Name[..1];
    public string Option => Buy ? $"{Name} · {Summary}" : Name;
    public string Subtitle => Details.FirstOrDefault()?.Title == Summary ? "" : Summary;
    public ImageSource? Portrait => Sprite == null ? Portraits.Get(Id, Name) :
        new CroppedBitmap(Sheets[Sprite[0]], new Int32Rect(Sprite[1], Sprite[2], 48, 48));

    static readonly BitmapImage[] Sheets = Enumerable.Range(0, 9).Select(i =>
        new BitmapImage(new Uri($"pack://application:,,,/RiftLive;component/Guide/item{i}.png"))).ToArray();
}

public record PlayerBuild(string Name, string Champion, string[] Items, string Primary, string Secondary, string[] Runes)
{
    public static List<PlayerBuild> Read(string path)
    {
        if (!File.Exists(path)) return [];
        var builds = JsonSerializer.Deserialize<List<PlayerBuild>>(File.ReadAllText(path));
        if (builds == null || builds.Any(b => b == null || string.IsNullOrWhiteSpace(b.Name)
            || b.Items?.Length != 6 || b.Runes?.Length != 7)) throw new JsonException();
        return builds;
    }

    public void Save(string path, List<PlayerBuild> builds)
    {
        var updated = builds.Where(b => !Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase)).Append(this);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(updated));
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}

public partial class GuidePane : UserControl
{
    public static readonly GuideEntry[] Catalog = JsonSerializer.Deserialize<GuideEntry[]>(App.Read("Guide/catalog.json"))!
        .OrderBy(e => e.Name).ToArray();
    public static readonly string BuildFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RiftLive", "builds.json");
    static readonly GuideEntry Empty = new("", "", "—", "", []);

    public GuidePane()
    {
        InitializeComponent();
        Lang.Changed += () =>
        {
            FillKind();
            Filter(this, new RoutedEventArgs());
            RefreshChoiceTitles();
        };
        Kind.SelectedValuePath = "Tag";
        FillKind();
        Kind.SelectedIndex = 0;
        Results.SelectionChanged += (_, _) => Info.ScrollToTop();
        Champion.ItemsSource = Catalog.Where(e => e.Kind == "Champions");
        var items = Catalog.Where(e => e.Buy).Prepend(Empty).ToArray();
        for (int i = 1; i <= 6; i++) { int index = i; AddChoice(Items, items, () => Lang.T("Guide.ItemNumber", index)); }
        Primary.ItemsSource = Catalog.Select(e => e.Tree).OfType<string>().Distinct().Order().ToArray();
        Primary.SelectedIndex = 0;
        try { Saved.ItemsSource = PlayerBuild.Read(BuildFile); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        { ShowNotice("Guide.BuildsUnreadable", warning: true); }
    }

    public void ShowBuilds(bool builds)
    {
        BuildEditor.Visibility = builds ? Visibility.Visible : Visibility.Collapsed;
        Library.Visibility = builds ? Visibility.Collapsed : Visibility.Visible;
    }

    // Rebuilt on language change; the selected kind is kept by its stable tag.
    void FillKind()
    {
        var selected = Kind.SelectedValue;
        Kind.ItemsSource = new[] { ("Champions", "Guide.KindChampions"), ("Items", "Guide.KindItems"), ("Runes", "Guide.KindRunes") }
            .Select(x => Lang.Item(x.Item2, x.Item1)).ToArray();
        if (selected != null) Kind.SelectedValue = selected;
    }

    void Filter(object sender, RoutedEventArgs e)
    {
        var query = Query.Text.Trim();
        var rows = Catalog.Where(x => x.Kind == Kind.SelectedValue as string &&
            (x.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
             || x.Summary.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        Results.ItemsSource = rows;
        Results.SelectedIndex = rows.Length == 0 ? -1 : 0;
        NoResults.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Info.Visibility = rows.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (rows.Length > 0) Results.ScrollIntoView(rows[0]);
        Count.Text = Lang.T("Guide.SearchCount", rows.Length, Lang.T(rows.Length == 1 ? "Guide.ResultsOne" : "Guide.ResultsMany"));
    }

    readonly List<(ComboBox Box, Func<string> Title)> choiceTitles = [];

    // The title follows the language: it is refreshed on the existing box, never rebuilt, so selections survive.
    void AddChoice(Panel target, GuideEntry[] choices, Func<string> title)
    {
        var box = new ComboBox { ItemsSource = choices,
            SelectedValuePath = "Id", IsTextSearchEnabled = true,
            MaxDropDownHeight = 280 };
        box.SetResourceReference(ItemsControl.ItemTemplateProperty, "IconChoice");
        TextSearch.SetTextPath(box, "Name");
        box.SelectedIndex = 0;
        var text = title();
        box.ToolTip = text;
        AutomationProperties.SetName(box, text);
        choiceTitles.Add((box, title));
        target.Children.Add(box);
    }

    void RefreshChoiceTitles()
    {
        choiceTitles.RemoveAll(x => !Items.Children.Contains(x.Box) && !PrimaryRunes.Children.Contains(x.Box) && !SecondaryRunes.Children.Contains(x.Box));
        foreach (var (box, title) in choiceTitles)
        {
            var text = title();
            box.ToolTip = text;
            AutomationProperties.SetName(box, text);
        }
    }

    void TreeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox box || box.SelectedItem is not string path) return;
        var main = box == Primary;
        if (main)
        {
            var old = Secondary.SelectedItem;
            Secondary.ItemsSource = Primary.Items.Cast<string>().Where(t => t != path).ToArray();
            Secondary.SelectedIndex = Math.Max(0, Secondary.Items.IndexOf(old));
        }
        var panel = main ? PrimaryRunes : SecondaryRunes;
        panel.Children.Clear();
        for (int row = main ? 0 : 1; row <= 3; row++)
        {
            var options = Catalog.Where(r => r.Tree == path && r.Row == row);
            int slot = row;
            AddChoice(panel, (main ? options : options.Prepend(Empty)).ToArray(),
                () => slot == 0 ? Lang.T("Guide.Keystone", path) : Lang.T("Guide.Slot", path, slot));
        }
    }

    IEnumerable<ComboBox> RuneBoxes => PrimaryRunes.Children.Cast<ComboBox>().Concat(SecondaryRunes.Children.Cast<ComboBox>());
    static string[] Values(IEnumerable<ComboBox> boxes) => boxes.Select(b => b.SelectedValue as string ?? "").ToArray();

    void ShowNotice(string key, bool warning = false)
    {
        Notice.SetResourceReference(TextBlock.TextProperty, key);
        Notice.Foreground = Palette.Brush(warning ? "Accent.Gold" : "Accent.Neutral");
    }

    void LoadBuild(object sender, RoutedEventArgs e)
    {
        if (Saved.SelectedItem is not PlayerBuild build) { ShowNotice("Guide.SelectSaved", warning: true); return; }
        BuildName.Text = build.Name;
        Champion.SelectedValue = build.Champion;
        Primary.SelectedItem = build.Primary;
        Secondary.SelectedItem = build.Secondary;
        var boxes = Items.Children.Cast<ComboBox>().Concat(RuneBoxes).ToArray();
        foreach (var (box, value) in boxes.Zip(build.Items.Concat(build.Runes))) box.SelectedValue = value;
        if (boxes.Any(b => b.SelectedIndex < 0) || Champion.SelectedIndex < 0)
            ShowNotice("Guide.PatchWarning", warning: true);
        else ShowNotice("Guide.BuildLoaded");
    }

    void Save(object sender, RoutedEventArgs e)
    {
        var name = BuildName.Text.Trim();
        var items = Values(Items.Children.Cast<ComboBox>());
        var runes = Values(RuneBoxes);
        if (name.Length == 0 || Champion.SelectedValue is not string champion || items.All(i => i == ""))
        { ShowNotice("Guide.EnterName", warning: true); return; }
        if (runes.Length != 7 || runes.Take(4).Contains("") || runes.Skip(4).Count(r => r != "") != 2
            || Primary.SelectedItem is not string primary || Secondary.SelectedItem is not string secondary || primary == secondary)
        { ShowNotice("Guide.RuneRule", warning: true); return; }

        try
        {
            var builds = PlayerBuild.Read(BuildFile);
            if (builds.Any(b => name.Equals(b.Name, StringComparison.OrdinalIgnoreCase)) &&
                MessageBox.Show(Lang.T("Guide.ReplaceBuild", name), "Rift Live", MessageBoxButton.YesNo,
                    MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            var build = new PlayerBuild(name, champion, items, primary, secondary, runes);
            build.Save(BuildFile, builds);
            Saved.ItemsSource = PlayerBuild.Read(BuildFile);
            Saved.SelectedIndex = Saved.Items.Count - 1;
            ShowNotice("Guide.Saved");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { ShowNotice("Guide.SaveFailed", warning: true); }
    }
}
