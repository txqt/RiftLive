using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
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
    const int VK_CONTROL = 0x11, VK_SHIFT = 0x10;
    const uint MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_ALT = 1, VK_O = 0x4F, VK_A = 0x41, VK_F = 0x46, VK_F9 = 0x78;

    [StructLayout(LayoutKind.Sequential)] struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string? cls, string? name);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [StructLayout(LayoutKind.Sequential)] struct NativePoint(int x, int y) { public int X = x, Y = y; }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);
    [DllImport("user32.dll")] static extern bool IntersectRect(out NativeRect result, in NativeRect a, in NativeRect b);
    delegate bool EnumWindowProc(IntPtr hwnd, IntPtr state);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowProc callback, IntPtr state);
    const int DWMWA_CLOAKED = 14;
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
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
    volatile Rect[] badgeRects = [];
    bool showBadges = true, showPanel = true, autoFilter = true;
    int offerRevision;
    bool reading;
    readonly bool toggleRegistered;
    bool fHeld;
    readonly AugmentSession session = new();
    readonly bool debug = Environment.GetCommandLineArgs().Contains("--overlay-debug");
    Match? match;
    Advice? advice;
    MayhemAugment[] augments = [];
    bool enabled = true;
    bool interactive;
    double scale = 1;
    int augmentsFor;
    DateTime nextAugmentsTry;
    string shownTips = "";
    string readKeys = "unavailable";

    static void Log(string message)
    {
        try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "riftlive-overlay.log"), $"{DateTimeOffset.Now:O} {message}\n"); }
        catch (IOException) { }
    }

    public Overlay(Window owner)
    {
        InitializeComponent();
        Guide.FontFamily = owner.FontFamily;
        TextElement.SetFontFamily(Panel, owner.FontFamily);
        foreach (var key in new object[] { "IconRow", "FocusRing", typeof(ComboBox), typeof(ScrollBar) })
            if (owner.TryFindResource(key) is { } resource) Resources[key] = resource;

        hotkeyWindow = new WindowInteropHelper(this).EnsureHandle();
        SetWindowLongPtr(hotkeyWindow, GWL_EXSTYLE, GetWindowLongPtr(hotkeyWindow, GWL_EXSTYLE) |
            new IntPtr(WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));
        HwndSource.FromHwnd(hotkeyWindow)?.AddHook(Hotkey);
        toggleRegistered = RegisterHotKey(hotkeyWindow, ToggleHotkey, MOD_CONTROL | MOD_SHIFT | 0x4000, VK_O);
        Log($"toggle hotkey registered: {toggleRegistered}");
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

        Lang.Changed += ChangeLanguage;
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
            Lang.Changed -= ChangeLanguage;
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
        if (code >= 0)
        {
            uint key = (uint)Marshal.ReadInt32(lParam);
            bool pressed = wParam == WM_KEYDOWN || wParam == WM_SYSKEYDOWN;
            if (key == VK_F && !pressed) fHeld = false;
            if (pressed && Down(VK_CONTROL) && Down(VK_SHIFT))
            {
                if (key == VK_O && !toggleRegistered) { enabled = !enabled; Follow(); }
                if (key == VK_F && !fHeld && enabled && watch.Active && GameFocused(GameWindow(), GetForegroundWindow()))
                {
                    fHeld = true;
                    ApplyMode(!interactive);
                    Follow();
                }
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    void ApplyMode(bool value)
    {
        interactive = value;
        long style = GetWindowLongPtr(hotkeyWindow, GWL_EXSTYLE).ToInt64();
        // Never take keyboard focus away from League, even when accepting mouse clicks.
        SetWindowLongPtr(hotkeyWindow, GWL_EXSTYLE, new IntPtr(interactive
            ? style & ~(long)WS_EX_TRANSPARENT : style | (long)WS_EX_TRANSPARENT));
        IsHitTestVisible = interactive;
        if (!interactive) Guide.Rarity.IsDropDownOpen = false;
        RefreshGuide();
    }

    void ChangeLanguage()
    {
        if (session.Readings.Length > 0) ShowBadges(session.Readings);
        if (match != null) Update(match);
        RefreshGuide();
    }

    public void Configure(bool badges, bool panel, bool filter)
    {
        if (showBadges == badges && showPanel == panel && autoFilter == filter) return;
        showBadges = badges;
        showPanel = panel;
        autoFilter = filter;
        if (session.Readings.Length > 0) ShowBadges(session.Readings);
        RefreshGuide();
        Follow();
    }

    void RefreshGuide()
    {
        bool visible = showPanel && augmentsFor > 0 && (interactive || session.Readings.Length > 0);
        Guide.FilterOffer(visible && autoFilter ? session.Readings : []);
        Guide.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible) return;
        Guide.Width = interactive ? 290 : 206;
        Guide.Display(augmentsFor, augments, advice, interactive);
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
    public static bool MayShow(bool enabled, bool focused, bool interactive, bool content, bool uncoveredOffer = false) =>
        enabled && content && (focused || interactive || uncoveredOffer);

    bool HasOverlayContent => Panel.Visibility == Visibility.Visible || Badges.Children.Count > 0 || Guide.Visibility == Visibility.Visible;

    void RefreshVisibility() => Follow();

    public void ShowAdvice(Advice? value)
    {
        advice = value;
        RefreshGuide();
        RefreshTips();
    }

    public void Update(Match? value)
    {
        if (augmentsFor > 0 && (value?.Mode != "ARAM Mayhem" || value.Me?.ChampionId != augmentsFor ||
            value.GameId > 0 && match?.GameId > 0 && value.GameId != match.GameId))
        {
            watch.Active = false;
            augmentsFor = 0;
            augments = [];
            session.Clear();
            CloseOffer();
            if (interactive) ApplyMode(false);
        }
        match = value;
        session.Update(value);
        if (value?.Me is { } me && value.Mode == "ARAM Mayhem" && me.ChampionId > 0)
        {
            if (me.ChampionId != augmentsFor)
            {
                augmentsFor = me.ChampionId;
                nextAugmentsTry = default;
                augments = MayhemAugment.Cached(me.ChampionId);
                Log($"augments: champion={me.ChampionId} cached={augments.Length}");
            }
            // A failed fetch must not leave the rest of the match without grades: retry with a backoff.
            if (augments.Length == 0 && DateTime.UtcNow >= nextAugmentsTry)
            {
                nextAugmentsTry = DateTime.UtcNow.AddSeconds(30);
                _ = LoadAugments(me.ChampionId);
            }
        }
        RefreshTips();
        Follow();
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
        var view = session.View(match, augments);
        var next = LiveTips.NextItem(advice, match.MyItems, session.Chosen);
        var enemy = LiveTips.EnemySummary(match);
        var mayhem = view.Hints;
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

    // Champ select normally warms the cache; this fallback covers a match that started without it.
    // Update retries it with a backoff, so one failed fetch does not cost the whole match's grades.
    async Task LoadAugments(int champion)
    {
        try
        {
            await MayhemAugment.Prefetch(champion, stop.Token);
            ReloadAugments(champion);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    public void ReloadAugments(int champion)
    {
        if (champion != augmentsFor || stop.IsCancellationRequested) return;
        augments = MayhemAugment.Cached(champion);
        Log($"augments: champion={champion} loaded={augments.Length} error={MayhemAugment.LastError ?? "none"}");
        if (session.Readings.Length > 0) ShowBadges(session.Readings);
        else RefreshGuide();
    }

    async Task ReadAugmentCards()
    {
        var game = GameWindow();
        Log($"read: game={game != IntPtr.Zero} match={(match != null)} me={(match?.Me != null)} mode={match?.Mode}");
        if (reading || !watch.Active || match?.Me == null ||
            !VisibleGame(game, GetForegroundWindow(), false, out var rect, out _)) return;
        reading = true;
        int revision = offerRevision, generation = watch.Generation;
        Hint.Text = Lang.T("Overlay.ReadingCards");
        RefreshTips();
        double scale = Math.Max(1, GetDpiForWindow(game) / 96.0);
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
            var readings = await Task.Run(() => AugmentReader.Recognize(image, scale, stop.Token), stop.Token);
            if (revision != offerRevision || generation != watch.Generation || !watch.Active || stop.IsCancellationRequested) return;
            Log($"read: {readings.Length} cards {string.Join(", ", readings.Select(r => $"{r.Augment.Name}@{r.Bounds.X:0},{r.Bounds.Y:0} {r.Bounds.Width:0}x{r.Bounds.Height:0}"))}");
            OnAugmentCards(readings, generation);
            watch.Recheck();
            Hint.Text = readings.Length == 0 ? Lang.T("Overlay.NoAugment") : "";
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or JsonException)
        {
            Log($"read failed: {ex}");
            Hint.Text = Lang.T("Overlay.ReadFailed");
        }
        finally { reading = false; }
        RefreshTips();
    }

    void ShowBadges(AugmentReading[] readings)
    {
        Badges.Children.Clear();
        session.Offer(readings);
        var view = session.View(match, augments);
        var rects = new List<Rect>();
        foreach (var shown in showBadges ? view.Badges : Array.Empty<AugmentBadge>())
        {
            var reading = shown.Reading;
            var badge = CardBadge(shown, scale, Width, Height);
            rects.Add(new Rect(Canvas.GetLeft(badge), Canvas.GetTop(badge), badge.DesiredSize.Width, badge.DesiredSize.Height));
            // Clickable only while the overlay is interactive (Ctrl+Shift+F); marks which augment was taken.
            badge.MouseLeftButtonDown += (_, _) =>
            {
                session.Choose(reading.Augment.Id);
                RefreshTips();
            };
            Badges.Children.Add(badge);
        }
        badgeRects = rects.ToArray();
        RefreshGuide();
        PickWatch.Text = view.Picks;
        Log($"badges: {readings.Length} pool={augments.Length} at {string.Join(", ", readings.Select(r => $"{(int)r.Bounds.X},{(int)r.Bounds.Y}"))} " +
            string.Join(" ", view.Badges.Select(b => $"{b.Reading.Augment.Id}:{b.Grade}")));
        RefreshVisibility();
    }

    public static Border CardBadge(AugmentBadge shown, double scale, double width, double height)
    {
        var ink = new SolidColorBrush(GradeColor(shown.Grade));
        var badge = new Border
        {
            Background = Palette.Brush("Surface.BadgeBackdrop"),
            BorderBrush = ink,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7 * scale, 1 * scale, 7 * scale, 1 * scale),
            Child = BadgeContent(shown, ink, scale)
        };
        badge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var bounds = shown.Reading.Bounds;
        var left = bounds.Left + (bounds.Width - badge.DesiredSize.Width) / 2;
        // Anchor to each title independently so missing OCR slots never shift the other cards.
        var top = bounds.Top - (double.IsFinite(height) ? height : 1080) * 0.17 - badge.DesiredSize.Height;
        Canvas.SetLeft(badge, double.IsFinite(width) ? Math.Clamp(left, 0, Math.Max(0, width - badge.DesiredSize.Width)) : left);
        Canvas.SetTop(badge, Math.Max(0, top));
        return badge;
    }

    static FrameworkElement BadgeContent(AugmentBadge badge, Brush ink, double scale)
    {
        var augment = badge.Reading.Augment;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (augment.IconUrl is { } url)
            row.Children.Add(new Image
            {
                Source = new BitmapImage(new Uri(url)),
                Width = 26 * scale, Height = 26 * scale,
                Margin = new Thickness(0, 0, 5 * scale, 0)
            });
        var lines = new StackPanel { Width = 178 * scale };
        row.Children.Add(lines);
        TextBlock Label(string text, Brush brush, double size = 12, bool bold = false) => new()
        {
            Text = text, Foreground = brush, FontSize = size * scale,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
        };
        lines.Children.Add(Label(augment.Label, new SolidColorBrush((Color)ColorConverter.ConvertFromString(augment.Color)), 13, true));
        if (badge.Stat is not { } stat)
        {
            lines.Children.Add(Label("—", Palette.Brush("Accent.Neutral")));
            return row;
        }

        var header = new DockPanel();
        var rank = Label($"{badge.Grade} {Math.Round(stat.Score * 100)}", ink, 18, true);
        rank.Margin = new Thickness(0, 0, 8 * scale, 0);
        header.Children.Add(rank);
        if (badge.Priority) header.Children.Add(Label(Lang.T("Mayhem.Priority"), ink, bold: true));
        var source = Label(stat.FromAramgg ? "ARAMGG" : "RiftLive", Palette.Brush("Accent.Muted"));
        source.TextAlignment = TextAlignment.Right;
        header.Children.Add(source);
        lines.Children.Insert(0, header);
        lines.Children.Add(Label(Lang.T("Mayhem.CardStats", MayhemAugment.Percent(stat.WinRate), MayhemAugment.Percent(stat.PickRate)),
            Palette.Brush("Accent.Silver")));
        lines.Children.Add(new Border { Background = ink, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 2, 0, 0), Height = 3 * scale, Width = lines.Width * stat.Score });
        return row;
    }

    void CloseOffer()
    {
        offerRevision++;
        session.CloseOffer();
        Badges.Children.Clear();
        badgeRects = [];
        PickWatch.Text = "";
        Hint.Text = "";
        RefreshGuide();
    }

    (int Left, int Top, int Width, int Height, double Scale)? GameRegion()
    {
        var game = GameWindow();
        if (!VisibleGame(game, GetForegroundWindow(), true, out var rect, out _)) return null;
        var dpi = GetDpiForWindow(game);
        return (rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top, dpi > 0 ? dpi / 96.0 : 1);
    }

    void OnAugmentCards(AugmentReading[] readings, int generation)
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(() => OnAugmentCards(readings, generation));
            return;
        }
        if (generation != watch.Generation || !watch.Active || stop.IsCancellationRequested) return;
        if (readings.Length == 0) { CloseOffer(); Follow(); }
        else
        {
            offerRevision++;
            Hint.Text = "";
            ShowBadges(readings);
        }
    }

    // Keeps the panel and badges readable at any resolution: sizes follow the game's physical height.
    void ApplyScale(int gameHeight)
    {
        var value = Math.Clamp(gameHeight / 1080.0, 0.75, 2);
        if (Math.Abs(value - scale) < 0.01) return;
        scale = value;
        Guide.LayoutTransform = new ScaleTransform(scale, scale);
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

    static bool GameFocused(IntPtr game, IntPtr foreground)
    {
        if (game == IntPtr.Zero || foreground == IntPtr.Zero) return false;
        if (game == foreground) return true;
        GetWindowThreadProcessId(game, out var gameProcess);
        GetWindowThreadProcessId(foreground, out var foregroundProcess);
        return gameProcess != 0 && gameProcess == foregroundProcess;
    }

    bool VisibleGame(IntPtr game, IntPtr foreground, bool allowUnfocused, out NativeRect rect, out bool focused)
    {
        rect = default;
        focused = false;
        if (game == IntPtr.Zero || !IsWindowVisible(game) || IsIconic(game) || !GetWindowRect(game, out rect) ||
            rect.Right <= rect.Left || rect.Bottom <= rect.Top) return false;
        focused = GameFocused(game, foreground);
        return focused || allowUnfocused && Uncovered(game, rect);
    }

    // League can display the first offer long before it regains focus. GDI reads the desktop,
    // so only use this fallback if the whole game is on-screen and nothing else covers it.
    bool Uncovered(IntPtr game, NativeRect area)
    {
        var monitor = MonitorFromPoint(new(area.Left, area.Top), 0);
        if (monitor == IntPtr.Zero || monitor != MonitorFromPoint(new(area.Right - 1, area.Bottom - 1), 0) ||
            DwmGetWindowAttribute(game, DWMWA_CLOAKED, out var hidden, sizeof(int)) != 0 || hidden != 0) return false;

        bool reachedGame = false;
        EnumWindows((window, state) =>
        {
            if (window == game) { reachedGame = true; return false; }
            if (window == hotkeyWindow || !IsWindowVisible(window) || IsIconic(window)) return true;
            if (!GetWindowRect(window, out var bounds)) return false;
            return !IntersectRect(out _, area, bounds) ||
                DwmGetWindowAttribute(window, DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 && cloaked != 0;
        }, IntPtr.Zero);
        return reachedGame;
    }

    void Follow()
    {
        var game = GameWindow();
        var foreground = GetForegroundWindow();
        bool offers = enabled && augmentsFor > 0 && (showBadges || showPanel);
        bool visible = VisibleGame(game, foreground, offers, out var rect, out var focused);
        bool active = offers && visible;
        if (interactive && (!active || !focused)) ApplyMode(false);
        if (watch.Active && !active) CloseOffer();
        watch.Active = active;
        if (match?.Me == null || !MayShow(enabled, focused, interactive, HasOverlayContent, active && session.Readings.Length > 0))
        {
            if (IsVisible)
            {
                Log($"hide: enabled={enabled} match={match != null} me={match?.Me != null} game={game != IntPtr.Zero} focused={focused} content={HasOverlayContent} foreground=0x{foreground:X}");
                Hide();
            }
            return;
        }
        var dpi = GetDpiForWindow(game);
        var fit = Fit(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top, dpi > 0 ? dpi / 96.0 : 1);
        if (Math.Abs(Left - fit.Left) > 0.5 || Math.Abs(Top - fit.Top) > 0.5)
        {
            Left = fit.Left;
            Top = fit.Top;
        }
        ApplyScale((int)fit.Height);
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
