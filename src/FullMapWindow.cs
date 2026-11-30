using System;
using System.Windows;
using System.Windows.Controls;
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
        if (hwnd == IntPtr.Zero)
        {
            hwnd = new WindowInteropHelper(this).EnsureHandle();
            long ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
            Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(ex | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW));
        }
        Show();
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, x, y, width, height, Native.SWP_NOACTIVATE);
    }
}

/// <summary>
/// The full map: a window covering the game's map square while its map screen is
/// open, with a panel in the free space on either side. None of them takes
/// keyboard focus, so the game keeps receiving the keys.
/// </summary>
public sealed class FullMapWindow : Window
{
    private readonly Config cfg;
    private readonly SidePanelWindow markersPanel, menuPanel;
    private IntPtr hwnd;
    private Native.RECT game;

    public FullMapView View { get; }

    public FullMapWindow(Services s, MapLayers layers)
    {
        cfg = s.Cfg;
        View = new FullMapView(cfg, layers, s.Player, s.Markers, s.Nav);
        markersPanel = new SidePanelWindow(new MarkersPanel(s.Markers));
        menuPanel = new SidePanelWindow(new MenuPanel(s));

        Title = "SCUM Map — full";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = new SolidColorBrush(Color.FromRgb(0x10, 0x13, 0x15));
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;

        // Small tabs in the top corners fold the side panels away and back.
        Border markersTab = Ui.Button("Мітки", () => Toggle(markersPanel, v => cfg.ShowMarkersPanel = v), size: 14);
        markersTab.HorizontalAlignment = HorizontalAlignment.Left;
        markersTab.VerticalAlignment = VerticalAlignment.Top;
        Border menuTab = Ui.Button("Навігатор", () => Toggle(menuPanel, v => cfg.ShowMenuPanel = v), size: 14);
        menuTab.HorizontalAlignment = HorizontalAlignment.Right;
        menuTab.VerticalAlignment = VerticalAlignment.Top;

        var root = new Grid();
        root.Children.Add(View);
        root.Children.Add(markersTab);
        root.Children.Add(menuTab);
        Content = root;

        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) return;
            markersPanel.Hide();
            menuPanel.Hide();
        };
        Closed += (_, _) =>
        {
            markersPanel.Close();
            menuPanel.Close();
        };
    }

    private void Toggle(SidePanelWindow panel, Action<bool> remember)
    {
        bool show = !panel.IsVisible;
        remember(show);
        cfg.Save();
        PlacePanels();
    }

    /// <summary>Shows the map exactly over the given window's map square (normally the game's).</summary>
    public void ShowOver(IntPtr target)
    {
        if (hwnd == IntPtr.Zero)
        {
            hwnd = new WindowInteropHelper(this).EnsureHandle();
            long ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
            Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(ex | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW));
        }

        Show();
        // The game draws its map as a square as tall as the window, centred horizontally
        // (x 420..1500 at 1920x1080). Cover exactly that. Sized in physical pixels straight
        // from the game's window, so DPI scaling cannot skew it.
        if (target != IntPtr.Zero && Native.GetWindowRect(target, out Native.RECT r) && r.Right > r.Left)
        {
            game = r;
            (int x, int y, int side) = Square();
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, x, y, side, side, Native.SWP_NOACTIVATE);
        }
        PlacePanels();
        // Fit once the new size has been laid out.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, View.Fit);
    }

    private (int X, int Y, int Side) Square()
    {
        int width = game.Right - game.Left, height = game.Bottom - game.Top;
        int side = Math.Min(width, height);
        return (game.Left + (width - side) / 2, game.Top + (height - side) / 2, side);
    }

    /// <summary>
    /// Puts the panels in the free strips beside the map square. When the game window leaves
    /// no room there (a square or portrait window), they overlap the map's own edges instead.
    /// </summary>
    private void PlacePanels()
    {
        if (!IsVisible || game.Right <= game.Left) return;
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        (int x, int y, int side) = Square();
        int free = x - game.Left;
        int wanted = (int)(400 * dpi), least = (int)(300 * dpi);
        int width = free >= least ? Math.Min(free, wanted) : Math.Min(least, side / 2);
        int top = y + (int)(34 * dpi), height = side - (int)(34 * dpi);

        if (cfg.ShowMarkersPanel) markersPanel.ShowAt(free >= least ? x - width : x, free >= least ? y : top, width, free >= least ? side : height);
        else markersPanel.Hide();
        if (cfg.ShowMenuPanel) menuPanel.ShowAt(free >= least ? x + side : x + side - width, free >= least ? y : top, width, free >= least ? side : height);
        else menuPanel.Hide();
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

        var root = new DockPanel { LastChildFill = true };
        Border header = Ui.Header("Налаштування");
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(PanelParts.Scroll(new SettingsPanel(s)));
        Content = root;
    }
}
