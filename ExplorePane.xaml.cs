using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace RiftLive;

public partial class ExplorePane : UserControl
{
    ListingRow[] rows = [];
    readonly Dictionary<string, ClassicPlan> plans = new() { ["Classic · Runes"] = new(), ["Classic · Masteries"] = new() };
    void UpdatePlan()
    {
        if (!plans.TryGetValue(Section, out var plan)) { Editor.Visibility = Visibility.Collapsed; return; }
        Editor.Visibility = Visibility.Visible;
        Total.Text = $"{plan.Count} / 30";
        PageText.Text = plan.Summary;
    }
    void Increase(object sender, RoutedEventArgs e) => Allocate(1);
    void Decrease(object sender, RoutedEventArgs e) => Allocate(-1);
    void Allocate(int delta)
    {
        if (Lines.SelectedItem is not ListingRow item) { PageText.Text = "Select a row first."; return; }
        if (plans[Section].Change(item, delta)) UpdatePlan();
        else PageText.Text = "Check the point limit, rune slots and earlier mastery rows.";
    }
    void Reset(object sender, RoutedEventArgs e) { plans[Section] = new(); UpdatePlan(); }
    void Preset(object sender, RoutedEventArgs e)
    {
        var file = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(RiotSettings.KeyFile)!,
            Section == "Classic · Runes" ? "classic-runes.json" : "classic-masteries.json");
        try
        {
            if (sender == RestorePlan)
            {
                if (rows.Length == 0) { PageText.Text = "Wait for the current catalog."; return; }
                plans[Section] = ClassicPlan.Load(file, rows);
                UpdatePlan();
                return;
            }
            if (plans[Section].Count == 0) return;
            if (System.IO.File.Exists(file) && MessageBox.Show("Replace this saved preset?", "Rift Live",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            plans[Section].Save(file);
            Total.Text = "Saved";
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { PageText.Text = "Preset unavailable or incompatible with the current catalog. Your plan is unchanged."; }
    }

    void Copy(object sender, RoutedEventArgs e)
    {
        if (plans[Section].Count == 0) return;
        try { Clipboard.SetText(Section + "\n" + plans[Section].Summary); Total.Text = "Copied"; }
        catch (System.Runtime.InteropServices.COMException) { Total.Text = "Copy failed"; }
    }
    CancellationTokenSource? current;
    string Section => (string)Sections.SelectedItem;
    public ExplorePane()
    {
        InitializeComponent();
        Sections.ItemsSource = Meta.Sections.Keys;
        Sections.SelectedIndex = 0;
        Sections.SelectionChanged += (_, _) => Load();
        Search.TextChanged += (_, _) => Filter();
        Lines.SelectionChanged += (_, _) => Read.Visibility = Lines.SelectedItem is ListingRow { Article: not null } ? Visibility.Visible : Visibility.Collapsed;
        IsVisibleChanged += (_, _) => { if (IsVisible) Load(); else current?.Cancel(); };
    }

    async void Load()
    {
        CloseReader();
        current?.Cancel();
        current?.Dispose();
        var pending = current = new();
        rows = [];
        UpdatePlan();
        Lines.ItemsSource = null;
        Search.Clear();
        Columns.Text = "";
        Summary.Text = $"Loading {Meta.SourceFor(Section)}…";
        try
        {
            var data = await Meta.Browse(Section, pending.Token);
            if (current != pending || pending.IsCancellationRequested) return;
            if (data.Length > 0 && data[0].Name == Section)
            {
                Columns.Text = data[0].Detail;
                data = data[1..];
            }
            rows = data;
            Filter();
        }
        catch (Exception ex) when (AdviceView.Unavailable(ex))
        {
            if (current == pending) Summary.Text = "Source unavailable. Choose another topic or open the source.";
        }
    }

    void Filter()
    {
        var text = Search.Text.Trim();
        var found = rows.Where(x => (x.Name + " " + x.Detail).Contains(text, StringComparison.OrdinalIgnoreCase)).ToArray();
        Lines.ItemsSource = found;
        Summary.Text = $"{Section}   /   {Meta.SourceFor(Section)}   ·   " + (rows.Length == 0 ? "No results from this source" : $"{found.Length} of {rows.Length} shown · Type to filter");
    }

    void ReadArticle(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) OpenArticle(sender, e); }
    void CloseReader()
    {
        if (Reader.Visibility != Visibility.Visible) return;
        current?.Cancel();
        Contents.ItemsSource = null;
        ArticleBody.Children.Clear();
        Reader.Visibility = Visibility.Collapsed;
        Browser.Visibility = Visibility.Visible;
    }

    void Back(object sender, RoutedEventArgs e)
    {
        CloseReader();
        Lines.Focus();
    }

    void Jump(object sender, SelectionChangedEventArgs e)
    {
        if (Contents.SelectedItem is TextBlock heading)
            ArticleScroll.ScrollToVerticalOffset(heading.TranslatePoint(new Point(), ArticleBody).Y);
    }

    async void OpenArticle(object sender, RoutedEventArgs e)
    {
        if (Lines.SelectedItem is not ListingRow { Article: { } path })
        {
            if (plans.ContainsKey(Section)) Allocate(1);
            return;
        }
        if (Reader.Visibility == Visibility.Visible) return;
        current?.Dispose();
        var pending = current = new();
        Browser.Visibility = Visibility.Collapsed;
        Reader.Visibility = Visibility.Visible;
        ArticleScroll.ScrollToTop();
        Contents.Visibility = Visibility.Hidden;
        TextBlock Paragraph(string text, int size = 16) => new()
        {
            Text = text, TextWrapping = TextWrapping.Wrap, FontSize = size,
            FontWeight = size > 16 ? FontWeights.SemiBold : FontWeights.Normal,
            LineHeight = size + 9, Margin = new Thickness(4, 4, 4, 8)
        };
        ArticleBody.Children.Add(Paragraph("Loading article…"));
        try
        {
            var article = await Meta.ReadArticle(path, pending.Token);
            if (current != pending || pending.IsCancellationRequested) return;
            ArticleBody.Children.Clear();
            var title = Paragraph(article.Title, 25);
            ArticleBody.Children.Add(title);
            ArticleBody.Children.Add(Paragraph("Blitz.gg   " + article.Byline, 14));
            var headings = new List<TextBlock> { title };
            foreach (var part in article.Parts)
            {
                if (part.Cells is { Length: > 0 } cells)
                {
                    var row = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 };
                    foreach (var cell in cells) row.Children.Add(Paragraph(cell, 14));
                    ArticleBody.Children.Add(row);
                    continue;
                }
                var line = Paragraph(part.Text, part.Heading ? 20 : 16);
                if (part.Heading) headings.Add(line);
                ArticleBody.Children.Add(line);
            }
            Contents.ItemsSource = headings;
            if (headings.Count > 1) Contents.Visibility = Visibility.Visible;
            Contents.SelectedIndex = 0;
        }
        catch (Exception ex) when (AdviceView.Unavailable(ex))
        {
            if (current != pending || pending.IsCancellationRequested) return;
            ArticleBody.Children.Clear();
            ArticleBody.Children.Add(Paragraph("Article unavailable. Open the original or try again later."));
        }
    }

    void OpenPage(object sender, RoutedEventArgs e)
    {
        var path = (Lines.SelectedItem as ListingRow)?.Article ?? Meta.Sections[Section];
        var url = path switch { "league-classic/items" => "https://op.gg/lol/classic/items",
            "champions/urf" => "https://op.gg/lol/modes/urf", _ => "https://blitz.gg/lol/" + path };
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { Summary.Text = "Could not open your browser."; }
    }
}
