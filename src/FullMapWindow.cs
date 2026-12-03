using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace ScumMap;

/// <summary>
/// A panel beside the map. Like the map, it never takes keyboard focus. It is an ordinary
/// opaque window on purpose: a see-through one is composed in software and feels sluggish.
/// </summary>
public sealed class SidePanelWindow : Window
{
    private IntPtr hwnd;

    public SidePanelWindow(UIElement content)
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = new SolidColorBrush(Color.FromRgb(0x12, 0x13, 0x14));
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Content = Ui.Panel(content);
    }

    /// <summary>Shows the panel at a rectangle given in physical screen pixels.</summary>
    public void ShowAt(int x, int y, int width, int height)
    {
        if (hwnd == IntPtr.Zero) hwnd = FullMapWindow.Quiet(this);
        Show();
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, x, y, width, height, Native.SWP_NOACTIVATE);
    }
}

/// <summary>The menu a right-click on the map opens: route to the point, or put one of the user's own markers there.</summary>
public sealed class MapMenu : Border
{
    public MapMenu(Services s, double x, double y, UserMarker? own, Action close, Action reopen)
    {
        Config cfg = s.Cfg;
        int colour = Math.Clamp(cfg.UserMarkerColor, 0, UserIcons.Colors.Length - 1);
        var stack = new StackPanel { Width = 234 };

        stack.Children.Add(Ui.Button("Маршрут сюди", () => { s.Nav.SetTarget(x, y); close(); }, accent: true));
        if (own is not null)
        {
            Border remove = Ui.Button($"Видалити мітку «{UserMarkers.Label(own)}»", () => { s.Custom.Remove(own); close(); });
            remove.Margin = new Thickness(0, 4, 0, 0);
            stack.Children.Add(remove);
        }

        TextBlock title = PanelParts.SubHeader($"Поставити мітку · {s.Custom.Active.Name}");
        title.Margin = new Thickness(2, 10, 2, 4);
        stack.Children.Add(title);

        var colours = new UniformGrid { Rows = 1, Margin = new Thickness(0, 0, 0, 6) };
        for (int i = 0; i < UserIcons.Colors.Length; i++)
        {
            int index = i;
            var swatch = new Border
            {
                Height = 18, Margin = new Thickness(2), Background = UserIcons.Colors[i].Fill, Cursor = Cursors.Hand,
                BorderBrush = i == colour ? Brushes.White : Ui.Line, BorderThickness = new Thickness(i == colour ? 2.5 : 1),
            };
            swatch.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                cfg.UserMarkerColor = index;
                cfg.Save();
                reopen();
            };
            colours.Children.Add(swatch);
        }
        stack.Children.Add(colours);

        TextBlock name = Ui.Label(" ", 14, Ui.Dim);
        name.HorizontalAlignment = HorizontalAlignment.Center;
        var icons = new UniformGrid { Columns = 6 };
        foreach ((string key, string label, _) in UserIcons.All)
        {
            var cell = new Border
            {
                Padding = new Thickness(4), Background = Brushes.Transparent, Cursor = Cursors.Hand,
                Child = new Image { Source = UserIcons.Badge(key, colour), Width = 31, Height = 31 },
            };
            cell.MouseEnter += (_, _) => { cell.Background = Ui.CellHover; name.Text = label; };
            cell.MouseLeave += (_, _) => { cell.Background = Brushes.Transparent; name.Text = " "; };
            cell.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                s.Custom.Add(key, colour, x, y);
                close();
            };
            icons.Children.Add(cell);
        }
        stack.Children.Add(icons);
        stack.Children.Add(name);

        Child = stack;
        Padding = new Thickness(6);
        Background = Ui.Make(0xFF, 0x12, 0x13, 0x14);
        BorderBrush = Ui.Dim;
        BorderThickness = new Thickness(1);
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;
    }
}

/// <summary>
/// The full map: a window covering the game's map square while its map screen is
/// open, with a panel in the free space on either side. None of them takes
/// keyboard focus, so the game keeps receiving the keys.
///
/// The map lives in one of two windows. Zoomed in, it is this ordinary opaque window, which
/// draws fast. Zoomed all the way out it moves into a see-through one and leaves its own
/// picture out, so the game's map (with its traders, loot zones and drops) shows through
/// and only the markers, the route and the player are drawn over it.
/// </summary>
public sealed class FullMapWindow : Window
{
    private readonly Services services;
    private readonly Config cfg;
    private readonly SidePanelWindow markersPanel, menuPanel;
    private readonly Window glass;
    private readonly Grid root = new();
    private IntPtr hwnd, glassHwnd;
    private Native.RECT game;
    private MapMenu? menu;
    private bool hostQueued;

    public FullMapView View { get; }
    /// <summary>True from ShowOver until HideMap, whichever of the two windows holds the map.</summary>
    public bool IsShown { get; private set; }

    public FullMapWindow(Services s, MapLayers layers)
    {
        services = s;
        cfg = s.Cfg;
        View = new FullMapView(cfg, layers, s.Player, s.Markers, s.Custom, s.Nav, s.Party);
        markersPanel = new SidePanelWindow(new MarkersPanel(s.Markers, s.Custom));
        menuPanel = new SidePanelWindow(new MenuPanel(s));

        Title = "SCUM Map — full";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = new SolidColorBrush(Color.FromRgb(0x10, 0x13, 0x15));
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;

        glass = new Window
        {
            Title = "SCUM Map — markers",
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Topmost = true,
            ShowInTaskbar = false,
            ShowActivated = false,
        };

        // Small tabs in the top corners fold the side panels away and back.
        Border markersTab = Ui.Button("Мітки", () => Toggle(markersPanel, v => cfg.ShowMarkersPanel = v), size: 14);
        markersTab.HorizontalAlignment = HorizontalAlignment.Left;
        markersTab.VerticalAlignment = VerticalAlignment.Top;
        Border menuTab = Ui.Button("Навігатор", () => Toggle(menuPanel, v => cfg.ShowMenuPanel = v), size: 14);
        menuTab.HorizontalAlignment = HorizontalAlignment.Right;
        menuTab.VerticalAlignment = VerticalAlignment.Top;

        root.Children.Add(View);
        root.Children.Add(markersTab);
        root.Children.Add(menuTab);
        Content = root;

        View.MenuRequested += OpenMenu;
        View.Pressed += CloseMenu;
        // Not at once: the view may be in the middle of handling the wheel that caused it.
        View.FitChanged += () =>
        {
            if (hostQueued) return;
            hostQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, () => { hostQueued = false; UpdateHost(); });
        };
        Closed += (_, _) =>
        {
            glass.Close();
            markersPanel.Close();
            menuPanel.Close();
        };
    }

    /// <summary>Gives a window its handle and makes it one that never takes focus or shows in Alt+Tab.</summary>
    internal static IntPtr Quiet(Window window)
    {
        IntPtr handle = new WindowInteropHelper(window).EnsureHandle();
        long ex = Native.GetWindowLongPtr(handle, Native.GWL_EXSTYLE).ToInt64();
        Native.SetWindowLongPtr(handle, Native.GWL_EXSTYLE, new IntPtr(ex | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW));
        return handle;
    }

    private void Toggle(SidePanelWindow panel, Action<bool> remember)
    {
        bool show = !panel.IsVisible;
        remember(show);
        cfg.Save();
        PlacePanels();
    }

    /// <summary>
    /// Creates the windows and lets each draw once, out of sight. With the game in front this first
    /// time can take many seconds, so it is done when the program starts rather than at the first
    /// press of the map key, where it would look like the map not opening.
    /// </summary>
    public void Prepare()
    {
        if (hwnd != IntPtr.Zero) return;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        hwnd = Quiet(this);
        long first = watch.ElapsedMilliseconds;
        glassHwnd = Quiet(glass);
        long second = watch.ElapsedMilliseconds;

        // Far off any screen; the see-through one has nothing in it yet and shows nothing anyway.
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, -32000, -32000, 200, 200, Native.SWP_NOACTIVATE);
        Native.SetWindowPos(glassHwnd, Native.HWND_TOPMOST, -32000, -32000, 200, 200, Native.SWP_NOACTIVATE);
        Show();
        glass.Show();
        Hide();
        glass.Hide();
        Log.Write(cfg, $"prepare: opaque handle {first} ms, see-through handle {second - first} ms, first show {watch.ElapsedMilliseconds - second} ms");
    }

    /// <summary>Shows the map exactly over the given window's map square (normally the game's).</summary>
    public void ShowOver(IntPtr target)
    {
        Prepare();

        // The game draws its map as a square as tall as the window, centred horizontally
        // (x 420..1500 at 1920x1080). Cover exactly that. Sized in physical pixels straight
        // from the game's window, so DPI scaling cannot skew it.
        if (target != IntPtr.Zero && Native.GetWindowRect(target, out Native.RECT r) && r.Right > r.Left) game = r;

        // The view comes back as it was left: same zoom, same place.
        bool wasFitted = View.AtFit;
        IsShown = true;
        UpdateHost();
        // Once the size has been laid out: a fitted view is fitted to it, a zoomed one only kept inside it.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, wasFitted ? View.Fit : View.KeepView);
    }

    /// <summary>For the self-check: which of the windows are on screen.</summary>
    internal string DebugState() =>
        $"shown={IsShown} opaque={IsVisible} glass={glass.IsVisible} seeThrough={View.SeeThrough} atFit={View.AtFit} "
        + $"markers={markersPanel.IsVisible} menu={menuPanel.IsVisible} cfg={cfg.ShowMarkersPanel}/{cfg.ShowMenuPanel} "
        + $"game={game.Left},{game.Top},{game.Right},{game.Bottom}";

    /// <summary>Takes the map and its panels off the screen.</summary>
    public void HideMap()
    {
        if (!IsShown) return;
        IsShown = false;
        Log.Write(cfg, "hide map");
        CloseMenu();
        Hide();
        glass.Hide();
        markersPanel.Hide();
        menuPanel.Hide();
    }

    /// <summary>Puts the map into the window that suits the zoom: see-through when fitted, opaque otherwise.</summary>
    private void UpdateHost()
    {
        if (!IsShown || hwnd == IntPtr.Zero) return;
        bool through = cfg.GameMapWhenZoomedOut && View.AtFit;
        Window to = through ? glass : this, from = through ? this : glass;
        if (!ReferenceEquals(to.Content, root))
        {
            from.Content = null;
            to.Content = root;
        }
        if (View.SeeThrough != through) View.SeeThrough = through;

        var watch = System.Diagnostics.Stopwatch.StartNew();
        to.Show();
        long shown = watch.ElapsedMilliseconds;
        if (game.Right > game.Left)
        {
            (int x, int y, int side) = Square();
            Native.SetWindowPos(through ? glassHwnd : hwnd, Native.HWND_TOPMOST, x, y, side, side, Native.SWP_NOACTIVATE);
        }
        long placed = watch.ElapsedMilliseconds;
        from.Hide();
        Log.Write(cfg, $"host timing: through={through} show={shown} ms, place={placed - shown} ms, hide other={watch.ElapsedMilliseconds - placed} ms");
        // The map has just been raised to the very top; the panels go back above it.
        PlacePanels();
        Log.Write(cfg, "host: " + DebugState());
    }

    private (int X, int Y, int Side) Square()
    {
        int width = game.Right - game.Left, height = game.Bottom - game.Top;
        int side = Math.Min(width, height);
        return (game.Left + (width - side) / 2, game.Top + (height - side) / 2, side);
    }

    // ---- Right-click menu ----

    private void OpenMenu(Point at, double x, double y, UserMarker? own)
    {
        CloseMenu();
        menu = new MapMenu(services, x, y, own, CloseMenu, () => OpenMenu(at, x, y, own));
        menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        // The first button lands under the pointer: a second click there routes at once.
        double left = Math.Clamp(at.X - 60, 4, Math.Max(4, root.ActualWidth - menu.DesiredSize.Width - 4));
        double top = Math.Clamp(at.Y - 20, 4, Math.Max(4, root.ActualHeight - menu.DesiredSize.Height - 4));
        menu.Margin = new Thickness(left, top, 0, 0);
        root.Children.Add(menu);
    }

    private void CloseMenu()
    {
        if (menu is null) return;
        root.Children.Remove(menu);
        menu = null;
    }

    /// <summary>
    /// Puts the panels in the free strips beside the map square. When the game window leaves
    /// no room there (a square or portrait window), they overlap the map's own edges instead.
    /// </summary>
    private void PlacePanels()
    {
        if (!IsShown || game.Right <= game.Left) return;
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        (int x, int y, int side) = Square();
        int free = x - game.Left;
        int wanted = (int)(400 * dpi), least = (int)(300 * dpi);
        int width = free >= least ? Math.Min(free, wanted) : Math.Min(least, side / 2);
        int top = y + (int)(34 * dpi), height = side - (int)(34 * dpi);

        Log.Write(cfg, $"panels: dpi={dpi} square={x},{y},{side} free={free} width={width} beside={free >= least}");
        if (cfg.ShowMarkersPanel) markersPanel.ShowAt(free >= least ? x - width : x, free >= least ? y : top, width, free >= least ? side : height);
        else markersPanel.Hide();
        if (cfg.ShowMenuPanel) menuPanel.ShowAt(free >= least ? x + side : x + side - width, free >= least ? y : top, width, free >= least ? side : height);
        else menuPanel.Hide();
        Log.Write(cfg, "panels: placed");
    }
}

/// <summary>The settings as an ordinary window, for when the game is not running.</summary>
public sealed class SettingsWindow : Window
{
    public SettingsWindow(Services s)
    {
        Title = "SCUM Map — налаштування";
        Width = 420;
        Height = 760;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(0x12, 0x13, 0x14));

        // The group is here too: a code is easier to paste and to copy with the game out of the way.
        var settings = new SettingsPanel(s);
        var party = new PartyPanel(s) { Visibility = Visibility.Collapsed };
        var pages = new Grid();
        pages.Children.Add(settings);
        pages.Children.Add(party);
        var tabs = new Segmented(new[] { ("settings", "Налаштування"), ("party", "Група") }, "settings", key =>
        {
            settings.Visibility = key == "settings" ? Visibility.Visible : Visibility.Collapsed;
            party.Visibility = key == "party" ? Visibility.Visible : Visibility.Collapsed;
        });
        tabs.Margin = new Thickness(8, 8, 8, 0);

        var root = new DockPanel { LastChildFill = true };
        Border header = Ui.Header("SCUM Map");
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(tabs, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(tabs);
        root.Children.Add(PanelParts.Scroll(pages));
        Content = root;
    }
}
