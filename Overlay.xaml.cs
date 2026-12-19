using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace RiftLive;

// External overlay: a click-through window pinned over the League game window.
// It reads only the local Live Client API data (via Match) and screenshots for OCR, never the game process.
public partial class Overlay : Window
{
    const int GWL_EXSTYLE = -20, ToggleHotkey = 1, ReadHotkey = 2;
    const int WS_EX_TRANSPARENT = 0x20, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80;
    const int WM_HOTKEY = 0x0312, WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x0100, WM_SYSKEYDOWN = 0x0104;
    const int VK_CONTROL = 0x11, VK_SHIFT = 0x10, VK_MENU = 0x12;
    const uint MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_ALT = 1, VK_O = 0x4F, VK_A = 0x41, VK_F = 0x46, VK_F9 = 0x78;

    [StructLayout(LayoutKind.Sequential)] struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string? cls, string? name);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    [DllImport("user32.dll")] static extern short GetKeyState(int key);
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, LowLevelKeyboardProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
    delegate IntPtr LowLevelKeyboardProc(int code, IntPtr wParam, IntPtr lParam);

    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly DispatcherTimer tipTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    readonly IntPtr hotkeyWindow;
    readonly LowLevelKeyboardProc keyboardProc;
    IntPtr keyboardHook;
    readonly CancellationTokenSource stop = new();
    readonly AugmentWatch watch;
    // Where the badges sit, so the next OCR pass masks them instead of reading our own text.
    readonly List<Rect> badgeRects = [];
    readonly MayhemAdvice.ElixirClock elixirClock = new();
    AugmentReading[] shownReadings = [];
    readonly bool debug = Environment.GetCommandLineArgs().Contains("--overlay-debug");
    Match? match;
    Advice? advice;
    MayhemAugment[] augments = [];
    // The augment the player confirmed by clicking its badge (Riot never exposes the choice).
    Augment? chosenAugment;
    int chosenId;
    bool enabled = true;
    bool interactive;
    double scale = 1;
    int augmentsFor;
    string shownTips = "";
    string readKeys = "Ctrl+Shift+A";

    static void Log(string message)
    {
        try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "riftlive-overlay.log"), $"{DateTimeOffset.Now:O} {message}\n"); }
        catch (IOException) { }
    }

    public Overlay(Window owner)
    {
        InitializeComponent();
        if (owner.TryFindResource("IconRow") is { } iconRow) Resources["IconRow"] = iconRow;

        hotkeyWindow = new WindowInteropHelper(this).EnsureHandle();
        SetWindowLongPtr(hotkeyWindow, GWL_EXSTYLE, GetWindowLongPtr(hotkeyWindow, GWL_EXSTYLE) |
            new IntPtr(WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));
        HwndSource.FromHwnd(hotkeyWindow)?.AddHook(Hotkey);
        Log($"toggle hotkey registered: {RegisterHotKey(hotkeyWindow, ToggleHotkey, MOD_CONTROL | MOD_SHIFT, VK_O)}");
        foreach (var (modifiers, key, label) in new[] { (MOD_CONTROL | MOD_SHIFT, VK_A, "Ctrl+Shift+A"), (MOD_CONTROL | MOD_ALT, VK_A, "Ctrl+Alt+A"), (0u, VK_F9, "F9") })
        {
            if (!RegisterHotKey(hotkeyWindow, ReadHotkey, modifiers, key)) continue;
            readKeys = label;
            break;
        }
        Log($"read hotkey registered: {readKeys}");
        Log("OCR languages: " + string.Join(", ", Windows.Media.Ocr.OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag)));
        keyboardProc = Keyboard;
        keyboardHook = SetWindowsHookEx(WH_KEYBOARD_LL, keyboardProc, GetModuleHandle(null), 0);
        Log($"keyboard hook installed: {keyboardHook != IntPtr.Zero}");

        Lang.Changed += () => { if (match != null) Update(match); };
        watch = new AugmentWatch(GameRegion, stop.Token) { Cards = OnAugmentCards, Log = message => Log(message), Debug = debug };
        watch.OwnRegions = () => badgeRects;
        watch.Start();

        timer.Tick += (_, _) => Follow();
        timer.Start();
        tipTimer.Tick += (_, _) =>
        {
            tipTimer.Stop();
            Panel.Visibility = Visibility.Collapsed;
            Hint.Text = "";
            MayhemWatch.Text = "";
            PickWatch.Text = "";
            RefreshVisibility();
        };
        Closed += (_, _) =>
        {
            timer.Stop();
            tipTimer.Stop();
            stop.Cancel();
            UnregisterHotKey(hotkeyWindow, ToggleHotkey);
            UnregisterHotKey(hotkeyWindow, ReadHotkey);
            if (keyboardHook != IntPtr.Zero) UnhookWindowsHookEx(keyboardHook);
        };
    }

    static bool Down(int key) => (GetKeyState(key) & 0x8000) != 0;

    IntPtr Keyboard(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && (wParam == WM_KEYDOWN || wParam == WM_SYSKEYDOWN))
        {
            uint key = (uint)Marshal.ReadInt32(lParam);
            bool control = Down(VK_CONTROL), shift = Down(VK_SHIFT), alt = Down(VK_MENU);
            if (key is VK_A or VK_O or VK_F9 && (control || shift || alt))
                Log($"key seen: ctrl={control} shift={shift} alt={alt} vk=0x{key:X2}");
            if (key == VK_A && control && (shift || alt)) { Log("read hotkey pressed (hook)"); _ = ReadAugmentCards(); }
            else if (key == VK_O && control && shift) { enabled = !enabled; Follow(); }
            else if (key == VK_F && control && shift) { interactive = !interactive; ApplyMode(); }
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    void ApplyMode()
    {
        var style = GetWindowLongPtr(hotkeyWindow, GWL_EXSTYLE);
        var flags = WS_EX_TRANSPARENT | WS_EX_NOACTIVATE;
        SetWindowLongPtr(hotkeyWindow, GWL_EXSTYLE, interactive
            ? new IntPtr(style.ToInt64() & ~flags)
            : new IntPtr(style.ToInt64() | flags));
        IsHitTestVisible = interactive;
        Focusable = interactive;
        Log($"interactive: {interactive}");
        if (interactive)
        {
            Follow();
            Activate();
        }
    }

    IntPtr Hotkey(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != WM_HOTKEY) return IntPtr.Zero;
        switch (wParam.ToInt32())
        {
            case ToggleHotkey:
                enabled = !enabled;
                Follow();
                break;
            case ReadHotkey:
                Log("read hotkey pressed");
                _ = ReadAugmentCards();
                break;
            default:
                return IntPtr.Zero;
        }
        handled = true;
        return IntPtr.Zero;
    }

    // Game window rect (physical pixels) to WPF device-independent units.
    public static Rect Fit(int left, int top, int width, int height, double scale) =>
        scale > 0 ? new(left / scale, top / scale, width / scale, height / scale)
        : throw new ArgumentOutOfRangeException(nameof(scale));

    // While a topmost window sits over a borderless game, Windows may drop the game's Independent Flip
    // and cap it at the display refresh rate. So the window is hidden outright, never made transparent.
    public static Visibility Shown(bool tips, bool badges) => tips || badges ? Visibility.Visible : Visibility.Hidden;

    // Badge colours are tokens in Palette.xaml; the letter only picks the token.
    public static Color GradeColor(string grade) => Palette.Color(grade switch
    {
        "S" => "Accent.Gold", "A" => "Accent.Teal", "B" => "Accent.Blue", "C" => "Accent.Neutral", "D" => "Accent.Red", _ => "Accent.Muted"
    });

    // A visible empty window is exactly what costs frames, so there must be something to draw.
    public static bool MayShow(bool enabled, bool focused, bool interactive, bool content) => enabled && content && (focused || interactive);

    // Clicking the chosen badge again clears it; anything else selects it.
    public static (int Id, bool Chosen) Toggle(int chosenId, int clickedId) => chosenId == clickedId ? (0, false) : (clickedId, true);

    public static string ChosenLine(Augment? chosen) => chosen == null ? "" : Lang.T("Mayhem.Chosen", chosen.Label);

    bool HasContent => Panel.Visibility == Visibility.Visible || Badges.Children.Count > 0;

    void RefreshVisibility() => Visibility = Shown(Panel.Visibility == Visibility.Visible, Badges.Children.Count > 0);

    public void ShowAdvice(Advice? value)
    {
        advice = value;
        RefreshTips();
    }

    public void Update(Match? value)
    {
        match = value;
        if (value?.Me is { } me && value.Mode == "ARAM Mayhem" && me.ChampionId > 0 && me.ChampionId != augmentsFor)
        {
            augmentsFor = me.ChampionId;
            // Prefetched during champ select; an empty cache just means no stats, never a request from here.
            augments = MayhemAugment.Cached(me.ChampionId) ?? [];
            if (augments.Length == 0) _ = LoadAugments(me.ChampionId);
        }
        if (value?.Mode != "ARAM Mayhem" && augmentsFor != 0)
        {
            augmentsFor = 0;
            augments = [];
            chosenAugment = null;
            chosenId = 0;
            ClearBadges();
        }
        RefreshTips();
        Follow();
    }

    // Mayhem-only hints: each is a heuristic and says why, so the player can judge it.
    string MayhemHints(Match match)
    {
        if (match.Mode != "ARAM Mayhem" || match.Me is not { } me) return "";
        var lines = new List<string>();
        if (ChosenLine(chosenAugment) is { Length: > 0 } chosenLine) lines.Add(chosenLine);
        if (MayhemAdvice.Anvil(me.ChampionId, match, chosenAugment) is { } anvil)
            lines.Add(Lang.T("Mayhem.Anvil", anvil.Shard, anvil.Reason));
        if (MayhemAdvice.Elixir(me.ChampionId, match, elixirClock.DrunkAt, chosenAugment) is { } elixir)
        {
            elixirClock.Update(match.Seconds, match.MyGold, elixir.State);
            lines.Add(Lang.T("Mayhem.Elixir", elixir.Elixir, Lang.T("Mayhem.State." + elixir.State.Replace(" ", "")), elixir.Reason));
        }
        if (MayhemAdvice.Boots(match) is { Sell: true } boots)
            lines.Add(Lang.T("Mayhem.Boots", boots.Reason));
        return string.Join("\n", lines);
    }

    void RefreshTips()
    {
        if (match?.Me == null)
        {
            Panel.Visibility = Visibility.Collapsed;
            tipTimer.Stop();
            RefreshVisibility();
            return;
        }
        var next = LiveTips.NextItem(advice, match.MyItems, chosenAugment);
        var enemy = LiveTips.EnemySummary(match);
        var mayhem = MayhemHints(match);
        NextText.Text = next?.Name ?? Lang.T("Overlay.NoItemSuggestion");
        NextIcons.ItemsSource = next == null ? null : Loadout.Icons([next.Value.Id]);
        EnemyWatch.Text = enemy;
        MayhemWatch.Text = mayhem;
        var key = $"{next?.Id}|{enemy}|{mayhem}|{Hint.Text}";
        if (key == shownTips) return;
        shownTips = key;
        Panel.Visibility = Visibility.Visible;
        tipTimer.Stop();
        tipTimer.Start();
        RefreshVisibility();
    }

    // Champ select normally warms the cache. This one-shot fallback covers a match that started
    // without it: it runs once per champion, never inside the OCR loop, and only redraws the badges.
    async Task LoadAugments(int champion)
    {
        try
        {
            await MayhemAugment.Prefetch(champion, stop.Token);
            if (champion != augmentsFor) return;
            augments = MayhemAugment.Cached(champion) ?? [];
            if (shownReadings.Length > 0) ShowBadges(shownReadings);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    async Task ReadAugmentCards()
    {
        var game = GameWindow();
        Log($"read: game={game != IntPtr.Zero} match={(match != null)} me={(match?.Me != null)} mode={match?.Mode}");
        if (game == IntPtr.Zero || match?.Me == null || !GetWindowRect(game, out var rect)) return;
        Hint.Text = Lang.T("Overlay.ReadingCards");
        RefreshTips();
        double scale = GetDpiForWindow(game) / 96.0;
        try
        {
            var image = AugmentReader.Capture(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
            if (debug)
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                using var file = File.Create(Path.Combine(Path.GetTempPath(), "riftlive-overlay-capture.png"));
                encoder.Save(file);
                Log("debug capture saved");
            }
            var readings = await AugmentReader.Recognize(image, scale, stop.Token);
            Log($"read: {readings.Length} cards {string.Join(", ", readings.Select(r => $"{r.Augment.Name}@{r.Bounds.X:0},{r.Bounds.Y:0} {r.Bounds.Width:0}x{r.Bounds.Height:0}"))}");
            ShowBadges(readings);
            Hint.Text = readings.Length == 0 ? Lang.T("Overlay.NoAugment") : "";
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or JsonException)
        {
            Log($"read failed: {ex}");
            Hint.Text = Lang.T("Overlay.ReadFailed");
        }
        RefreshTips();
    }

    void ShowBadges(AugmentReading[] readings)
    {
        ClearBadges();
        shownReadings = readings;
        // A new offer drops the choice made on the previous one.
        if (readings.All(reading => reading.Augment.Id != chosenId))
        {
            chosenAugment = null;
            chosenId = 0;
        }
        foreach (var reading in readings)
        {
            var stat = augments.FirstOrDefault(a => a.Id == reading.Augment.Id);
            var grade = stat?.Grade(augments) ?? "?";
            var color = GradeColor(grade);
            var badge = new Border
            {
                Background = Palette.Brush("Surface.BadgeBackdrop"),
                BorderBrush = new SolidColorBrush(color),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7 * scale, 1 * scale, 7 * scale, 1 * scale),
                Child = BadgeContent(reading.Augment, color, stat == null ? grade : $"{grade} {stat.WinRate * 100:0}%")
            };
            badge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var left = reading.Bounds.Left + (reading.Bounds.Width - badge.DesiredSize.Width) / 2;
            // shortcut: card geometry comes from the window height, not from jittery OCR bounds; upgrade to real card detection if the UI changes
            var top = reading.Bounds.Bottom + Math.Max(24, (double.IsNaN(Height) ? 1080 : Height) * 0.145);
            Canvas.SetLeft(badge, left);
            Canvas.SetTop(badge, top);
            badgeRects.Add(new Rect(left, top, badge.DesiredSize.Width, badge.DesiredSize.Height));
            // Clickable only while the overlay is interactive (Ctrl+Shift+F); marks which augment was taken.
            badge.MouseLeftButtonDown += (_, _) =>
            {
                var (id, chosen) = Toggle(chosenId, reading.Augment.Id);
                chosenId = id;
                chosenAugment = chosen ? reading.Augment : null;
                RefreshTips();
            };
            Badges.Children.Add(badge);
        }
        var traits = match?.Me is { } player ? LiveTips.Traits(player.ChampionId) : default;
        PickWatch.Text = string.Join("\n", MayhemAdvice.Pick(readings.Select(reading => reading.Augment).ToArray(), augments, traits.Magic, traits.Physical)
            .Select(pick => pick.Line));
        Log($"badges: {readings.Length} at {string.Join(", ", readings.Select(r => $"{(int)r.Bounds.X},{(int)r.Bounds.Y}"))}");
        RefreshVisibility();
    }

    FrameworkElement BadgeContent(Augment augment, Color color, string text)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (augment.IconUrl is { } url)
            row.Children.Add(new Image
            {
                Source = new BitmapImage(new Uri(url)),
                Width = 16 * scale,
                Height = 16 * scale,
                Margin = new Thickness(0, 0, 5 * scale, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
        row.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 15 * scale,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(color)
        });
        return row;
    }

    void ClearBadges()
    {
        Badges.Children.Clear();
        badgeRects.Clear();
        PickWatch.Text = "";
        RefreshVisibility();
    }

    (int Left, int Top, int Width, int Height, double Scale)? GameRegion()
    {
        var game = GameWindow();
        if (game == IntPtr.Zero || !GetWindowRect(game, out var rect) || rect.Right <= rect.Left || rect.Bottom <= rect.Top) return null;
        var dpi = GetDpiForWindow(game);
        return (rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top, dpi > 0 ? dpi / 96.0 : 1);
    }

    void OnAugmentCards(AugmentReading[] readings)
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(() => OnAugmentCards(readings));
            return;
        }
        if (readings.Length == 0) ClearBadges();
        else ShowBadges(readings);
    }

    // Keeps the panel and badges readable at any resolution: sizes follow the game's physical height.
    void ApplyScale(int gameHeight)
    {
        var value = Math.Clamp(gameHeight / 1080.0, 0.75, 2);
        if (Math.Abs(value - scale) < 0.01) return;
        scale = value;
        Panel.Width = 330 * scale;
        Panel.Padding = new Thickness(12 * scale, 8 * scale, 12 * scale, 8 * scale);
        Panel.Margin = new Thickness(16 * scale);
        NextLabel.FontSize = 12 * scale;
        NextText.FontSize = 13 * scale;
        EnemyWatch.FontSize = 12 * scale;
        Hint.FontSize = 11 * scale;
    }

    static IntPtr GameWindow()
    {
        // shortcut: in-game window matched by class, then legacy title; verify against a live client
        var game = FindWindow("RiotWindowClass", null);
        return game != IntPtr.Zero ? game : FindWindow(null, "League of Legends (TM) Client");
    }

    void Follow()
    {
        var game = GameWindow();
        var foreground = GetForegroundWindow();
        GetWindowThreadProcessId(game, out var gameProcess);
        GetWindowThreadProcessId(foreground, out var foregroundProcess);
        bool focused = game != IntPtr.Zero && IsWindowVisible(game) &&
            (foreground == game || gameProcess != 0 && gameProcess == foregroundProcess);
        // The augment watcher only runs while the game is in front and the mode has augment offers.
        watch.Active = enabled && focused && match?.Me != null && match.Mode == "ARAM Mayhem";
        if (match?.Me == null || !MayShow(enabled, focused, interactive, HasContent))
        {
            if (IsVisible)
            {
                Log($"hide: enabled={enabled} match={match != null} me={match?.Me != null} game={game != IntPtr.Zero} focused={focused} content={HasContent} foreground=0x{foreground:X}");
                Hide();
            }
            return;
        }
        GetWindowRect(game, out var rect);
        if (rect.Right <= rect.Left || rect.Bottom <= rect.Top)
        {
            if (IsVisible) Hide();
            return;
        }
        var dpi = GetDpiForWindow(game);
        var fit = Fit(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top, dpi > 0 ? dpi / 96.0 : 1);
        if (Math.Abs(Left - fit.Left) > 0.5 || Math.Abs(Top - fit.Top) > 0.5)
        {
            Left = fit.Left;
            Top = fit.Top;
        }
        ApplyScale(rect.Bottom - rect.Top);
        if (double.IsNaN(Width) || Math.Abs(Width - fit.Width) > 0.5 || Math.Abs(Height - fit.Height) > 0.5)
        {
            Width = fit.Width;
            Height = fit.Height;
        }
        if (!IsVisible)
        {
            Log($"show: game=0x{game:X} foreground=0x{foreground:X} size={fit.Width:0}x{fit.Height:0}");
            Show();
        }
    }
}
