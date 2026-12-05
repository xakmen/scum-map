using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace ScumMap;

/// <summary>The minimap: a small borderless always-on-top window that never takes focus from the game.</summary>
public sealed class MainWindow : Window
{
    private const int HotkeyToggle = 1, HotkeyLock = 2, HotkeyZoomIn = 3, HotkeyZoomOut = 4;

    private readonly Config cfg;
    private readonly MapView view;
    private readonly Services services;
    private readonly FullMapWindow fullMap;
    private readonly DispatcherTimer saveSoon;
    private DispatcherTimer? fullMapCheck, awayCheck;
    private IntPtr gameWindow;
    private SettingsWindow? settingsWindow;
    private Tracker? tracker;
    private HwndSource? source;
    private Forms.NotifyIcon? tray;
    private Forms.ToolStripMenuItem? lockItem;
    private IntPtr focusBeforeEdit;

    public MainWindow(Config cfg)
    {
        this.cfg = cfg;
        var layers = new MapLayers(cfg, Dispatcher);
        var markers = new MarkerStore(cfg);
        view = new MapView(cfg, layers, markers);
        RoadGrid? roads = RoadGrid.TryLoad(RoadGrid.DefaultPath);
        var nav = new Navigator(cfg, roads)
        {
            Player = () => view.HasFix ? (view.PlayerX, view.PlayerY) : null,
        };
        nav.Changed += view.InvalidateVisual;
        view.Nav = nav;
        var custom = new UserMarkers(cfg);
        custom.Changed += view.InvalidateVisual;
        view.Custom = custom;
        var party = new Party(cfg, roads);
        party.Moved += view.InvalidateVisual;
        nav.Changed += party.ShareTarget; // the group sees where the player is heading
        view.Party = party;

        services = new Services
        {
            Cfg = cfg, Markers = markers, Custom = custom, Nav = nav, Player = view, Updater = new Updater(cfg), Party = party,
        };
        services.SettingsChanged = ApplySettings;
        services.MoveMinimap = () => { if (cfg.Locked) ToggleLock(); };
        services.CaptureKey = callback => tracker?.CaptureNextKey(callback);
        services.CaptureHotkey = callback => tracker?.CaptureNextKey(vk =>
        {
            int mods = (Native.IsDown(Native.VK_MENU) ? 1 : 0) | (Native.IsDown(Native.VK_CONTROL) ? 2 : 0)
                | (Native.IsDown(Native.VK_SHIFT) ? 4 : 0);
            callback(vk == Native.VK_ESCAPE ? 0 : (mods << 16) | vk);
        }, skipModifiers: true);
        services.Quit = Close;
        fullMap = new FullMapWindow(services, layers);

        // Sliders fire many changes in a row; write the file once they settle.
        saveSoon = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        saveSoon.Tick += (_, _) => { saveSoon.Stop(); cfg.Save(); };

        Title = "SCUM Map";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Width = Height = Math.Clamp(cfg.WindowSize, 160, 900);
        Opacity = Math.Clamp(cfg.Opacity, 0.2, 1);
        Left = cfg.WindowX;
        Top = cfg.WindowY;
        Content = view;

        MouseLeftButtonDown += (_, _) => { if (!cfg.Locked) DragMove(); };
        MouseWheel += (_, e) => OnWheel(e);
        // In setup mode the map has keyboard focus, so Esc or Enter can finish it.
        KeyDown += (_, e) => { if (!cfg.Locked && e.Key is Key.Escape or Key.Enter) ToggleLock(); };
        SourceInitialized += OnSourceInitialized;
        Closed += OnClosed;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        source = HwndSource.FromHwnd(hwnd);
        source.AddHook(WndProc);
        KeepOnScreen();
        ApplyWindowStyle();

        RegisterHotkeys();

        tracker = new Tracker(cfg, source);
        tracker.MapOpen = () => fullMap.IsShown;
        tracker.Sample += view.AddSample;
        tracker.Sample += services.Party.Report;
        tracker.StatusChanged += view.SetStatus;
        tracker.GameUiChanged += open =>
        {
            UpdateViewVisibility();
            Log.Write(cfg, $"game ui {(open ? "open" : "closed")}");
        };
        // The pointer vanishing is no reason to take the full map away: it does so at times with
        // the game's map still open. The map leaves on the map key, Esc or Tab, or with the game itself.
        tracker.FocusChanged += focused =>
        {
            Log.Write(cfg, $"game {(focused ? "in front" : "not in front")}");
            if (!focused) WatchWhileAway();
        };
        tracker.KeyPressed += OnGameKey;
        view.EditMode = !cfg.Locked;

        CreateTray();
        // Pay for the full map's first appearance now, not at the first press of the map key.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, fullMap.Prepare);
        services.Updater.Changed += OnUpdaterChanged;
        if (cfg.AutoCheckUpdates && Updater.IsValidRepo(services.Updater.Repo)) _ = services.Updater.CheckAsync();
        services.Party.Resume();
    }

    /// <summary>Applies changed settings to everything that is already on screen.</summary>
    private void ApplySettings()
    {
        Width = Height = Math.Clamp(cfg.WindowSize, 160, 900);
        Opacity = Math.Clamp(cfg.Opacity, 0.2, 1);
        view.InvalidateVisual();
        tracker?.ApplyInterval();
        RegisterHotkeys();
        UpdateViewVisibility();
        services.Nav.Update();
        saveSoon.Stop();
        saveSoon.Start();
    }

    private bool announcedUpdate;

    private void OnUpdaterChanged()
    {
        if (announcedUpdate || !services.Updater.UpdateAvailable || tray is null) return;
        announcedUpdate = true;
        tray.ShowBalloonTip(8000, "SCUM Map", $"Доступна версія {services.Updater.Latest}. Оновити можна в налаштуваннях.",
            Forms.ToolTipIcon.Info);
    }

    /// <summary>A saved position on a monitor that is no longer connected would hide the window.</summary>
    private void KeepOnScreen()
    {
        double vx = SystemParameters.VirtualScreenLeft, vy = SystemParameters.VirtualScreenTop;
        double vw = SystemParameters.VirtualScreenWidth, vh = SystemParameters.VirtualScreenHeight;
        if (Left < vx || Top < vy || Left + Width > vx + vw || Top + Height > vy + vh)
        {
            Left = vx + 40;
            Top = vy + 40;
        }
    }

    private void ApplyWindowStyle()
    {
        if (source is null) return;
        long ex = Native.GetWindowLongPtr(source.Handle, Native.GWL_EXSTYLE).ToInt64();
        ex |= Native.WS_EX_TOOLWINDOW;
        // Locked: never take focus and let clicks pass through to the game.
        const long lockedStyles = Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT;
        if (cfg.Locked) ex |= lockedStyles;
        else ex &= ~lockedStyles;
        Native.SetWindowLongPtr(source.Handle, Native.GWL_EXSTYLE, new IntPtr(ex));
    }

    /// <summary>(Re)registers the global hotkeys from the settings and names them in the tray menu.</summary>
    private void RegisterHotkeys()
    {
        if (source is null) return;
        (int Id, int Code)[] keys =
        {
            (HotkeyToggle, cfg.HotkeyToggle), (HotkeyLock, cfg.HotkeyMove),
            (HotkeyZoomIn, cfg.HotkeyZoomIn), (HotkeyZoomOut, cfg.HotkeyZoomOut),
        };
        foreach ((int id, int code) in keys)
        {
            Native.UnregisterHotKey(source.Handle, id);
            // The modifier bits in the settings are the very ones RegisterHotKey takes.
            if ((code & 0xFFFF) != 0)
                Native.RegisterHotKey(source.Handle, id, (uint)(code >> 16) & 7 | Native.MOD_NOREPEAT, (uint)(code & 0xFFFF));
        }
        if (toggleItem is not null) toggleItem.Text = $"Показати / сховати мінікарту  ({PanelParts.HotkeyName(cfg.HotkeyToggle)})";
        if (lockItem is not null) lockItem.Text = $"Пересунути мінікарту  ({PanelParts.HotkeyName(cfg.HotkeyMove)})";
    }

    private Forms.ToolStripMenuItem? toggleItem;

    private void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Налаштування", null, (_, _) => ShowSettings());
        toggleItem = new Forms.ToolStripMenuItem("Показати / сховати мінікарту", null, (_, _) => ToggleVisible());
        menu.Items.Add(toggleItem);
        lockItem = new Forms.ToolStripMenuItem("Пересунути мінікарту", null, (_, _) => ToggleLock())
        {
            Checked = !cfg.Locked,
        };
        menu.Items.Add(lockItem);
        RegisterHotkeys(); // names the two items above
        menu.Items.Add("Перевірити оновлення", null, (_, _) =>
        {
            ShowSettings();
            _ = services.Updater.CheckAsync();
        });
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Вихід", null, (_, _) => Close());

        System.Drawing.Icon? icon = null;
        try { icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? ""); }
        catch (Exception) { /* fall back to the stock icon below */ }

        tray = new Forms.NotifyIcon
        {
            Icon = icon ?? System.Drawing.SystemIcons.Application,
            Text = $"SCUM Map {Updater.Current}",
            ContextMenuStrip = menu,
            Visible = true,
        };
        tray.DoubleClick += (_, _) => ShowSettings();
    }

    private void ShowSettings()
    {
        if (settingsWindow is null)
        {
            settingsWindow = new SettingsWindow(services);
            settingsWindow.Closed += (_, _) => settingsWindow = null;
            settingsWindow.Show();
        }
        settingsWindow.Activate();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != Native.WM_HOTKEY) return IntPtr.Zero;
        switch (wParam.ToInt32())
        {
            case HotkeyToggle: ToggleVisible(); break;
            case HotkeyLock: ToggleLock(); break;
            case HotkeyZoomIn: view.Zoom(0.8); break;
            case HotkeyZoomOut: view.Zoom(1.25); break;
        }
        handled = true;
        return IntPtr.Zero;
    }

    private void ToggleVisible()
    {
        if (IsVisible) Hide();
        else Show();
    }

    /// <summary>
    /// Locked: clicks pass through and the map hides behind the game's own screens.
    /// Unlocked is the setup mode: the map stays visible and takes the mouse.
    /// </summary>
    private void ToggleLock()
    {
        cfg.Locked = !cfg.Locked;
        if (lockItem is not null) lockItem.Checked = !cfg.Locked;
        ApplyWindowStyle();
        view.EditMode = !cfg.Locked;
        UpdateViewVisibility();

        if (cfg.Locked)
        {
            SaveLayout();
            // Hand the keyboard and mouse back to whatever had them, normally the game.
            if (focusBeforeEdit != IntPtr.Zero && Native.IsWindow(focusBeforeEdit))
                Native.SetForegroundWindow(focusBeforeEdit);
            focusBeforeEdit = IntPtr.Zero;
        }
        else if (source is not null)
        {
            HideFullMap();
            // Taking focus makes the game release the mouse, so the pointer appears
            // without opening the inventory. Then put it on the map.
            IntPtr foreground = Native.GetForegroundWindow();
            if (foreground != source.Handle) focusBeforeEdit = foreground;
            if (!IsVisible) Show();
            Native.SetForegroundWindow(source.Handle);
            Point centre = PointToScreen(new Point(ActualWidth / 2, ActualHeight * 0.7));
            Native.SetCursorPos((int)centre.X, (int)centre.Y);
        }
    }

    // ---- Full-screen map ----
    // The game's own map key is left alone: the game opens its map screen (which frees the
    // mouse pointer) and this window simply covers it, then leaves when the game's map does.

    private void OnGameKey(int vk)
    {
        if (!cfg.FullMapEnabled) return;
        if (vk == cfg.MapKeyVk || vk == Native.VK_ESCAPE || vk == Native.VK_TAB)
            Log.Write(cfg, $"key 0x{vk:X2}, map shown={fullMap.IsShown}, locked={cfg.Locked}, game ui={tracker?.GameUiOpen}");
        if (vk == cfg.MapKeyVk)
        {
            if (fullMap.IsShown) HideFullMap();
            else ShowFullMap();
        }
        else if (vk == Native.VK_ESCAPE || vk == Native.VK_TAB)
        {
            HideFullMap();
        }
    }

    private void ShowFullMap()
    {
        if (!cfg.Locked) return; // setup mode owns the mouse
        gameWindow = Native.GetForegroundWindow();
        fullMap.ShowOver(gameWindow);

        // If the game did not actually open its map (no pointer appeared), step aside again.
        fullMapCheck?.Stop();
        fullMapCheck = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        fullMapCheck.Tick += (_, _) =>
        {
            fullMapCheck?.Stop();
            Log.Write(cfg, $"check after opening: game ui={tracker?.GameUiOpen}");
            if (tracker is not { GameUiOpen: true }) HideFullMap();
        };
        fullMapCheck.Start();
    }

    /// <summary>
    /// The game is no longer in front. Working on another monitor leaves the map where it is;
    /// a window coming to the front on the game's own monitor would end up under the map, so then it goes.
    /// </summary>
    private void WatchWhileAway()
    {
        awayCheck?.Stop();
        if (!fullMap.IsShown) return;
        awayCheck = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        awayCheck.Tick += (_, _) =>
        {
            if (!fullMap.IsShown || tracker is { GameFocused: true })
            {
                awayCheck?.Stop();
                return;
            }
            IntPtr front = Native.GetForegroundWindow();
            if (front == IntPtr.Zero) return;
            Native.GetWindowThreadProcessId(front, out uint pid);
            if (pid == (uint)Environment.ProcessId) return; // our own settings window
            if (Native.MonitorFromWindow(front, 2) != Native.MonitorFromWindow(gameWindow, 2)) return;
            Log.Write(cfg, "another window came to the front on the game's monitor");
            HideFullMap();
        };
        awayCheck.Start();
    }

    private void HideFullMap()
    {
        awayCheck?.Stop();
        fullMapCheck?.Stop();
        fullMap.HideMap();
    }

    /// <summary>Hides only the drawing, so this never fights with the user's own show/hide toggle.</summary>
    private void UpdateViewVisibility()
    {
        bool hide = cfg.Locked && cfg.HideWhenCursorVisible && tracker is { GameUiOpen: true };
        view.Visibility = hide ? Visibility.Hidden : Visibility.Visible;
    }

    private void OnWheel(MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            Width = Height = Math.Clamp(Width + (e.Delta > 0 ? 20 : -20), 160, 900);
            return;
        }
        view.Zoom(e.Delta > 0 ? 0.8 : 1.25);
    }

    private void SaveLayout()
    {
        cfg.WindowX = Left;
        cfg.WindowY = Top;
        cfg.WindowSize = Width;
        cfg.Save();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (source is not null)
        {
            for (int id = HotkeyToggle; id <= HotkeyZoomOut; id++) Native.UnregisterHotKey(source.Handle, id);
        }
        tracker?.Dispose();
        services.Party.Dispose();
        fullMapCheck?.Stop();
        saveSoon.Stop();
        settingsWindow?.Close();
        fullMap.Close();
        if (tray is not null)
        {
            tray.Visible = false;
            tray.Dispose();
        }
        SaveLayout();
    }
}
