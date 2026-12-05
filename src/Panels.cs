using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ScumMap;

internal static class PanelParts
{
    public static Image Badge(MarkerCategory category, double size = 18) =>
        new() { Source = category.Badge, Width = size, Height = size };

    public static ScrollViewer Scroll(UIElement content) => new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, // the wheel scrolls; a Windows scrollbar would break the look
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Focusable = false,
        Content = content,
    };

    public static TextBlock SubHeader(string text)
    {
        TextBlock label = Ui.Label(text.ToUpperInvariant(), 14, Ui.Accent, bold: true);
        label.Margin = new Thickness(8, 12, 8, 2);
        return label;
    }

    public static string KeyName(int vk) => vk switch
    {
        0x6F => "NumPad /",
        0x6A => "NumPad *",
        0x6D => "NumPad -",
        0x6B => "NumPad +",
        >= 0x60 and <= 0x69 => "NumPad " + (vk - 0x60),
        0x21 => "PgUp",
        0x22 => "PgDn",
        _ => KeyInterop.KeyFromVirtualKey(vk).ToString(),
    };

    /// <summary>A key combination as stored in the settings: modifiers in the high word, the key in the low one.</summary>
    public static string HotkeyName(int code)
    {
        if ((code & 0xFFFF) == 0) return "—";
        int mods = code >> 16;
        return ((mods & 2) != 0 ? "Ctrl+" : "") + ((mods & 1) != 0 ? "Alt+" : "") + ((mods & 4) != 0 ? "Shift+" : "")
            + KeyName(code & 0xFFFF);
    }
}

/// <summary>Left panel of the full map: which marker categories are shown.</summary>
public sealed class MarkersPanel : DockPanel
{
    private readonly MarkerStore markers;
    private readonly List<(CheckRow Row, MarkerCategory Category)> rows = new();
    private readonly List<(Border Tick, TextBlock Count, List<MarkerCategory> Group)> sections = new();

    public UserGroupsBox Groups { get; }

    public MarkersPanel(MarkerStore markers, UserMarkers custom)
    {
        this.markers = markers;
        LastChildFill = true;

        Border header = Ui.Header($"Мітки · {markers.Count}");
        SetDock(header, Dock.Top);
        Children.Add(header);

        var buttons = new UniformGridRow(
            Ui.Button("Усі", () => SetAll(true)),
            Ui.Button("Жодної", () => SetAll(false)));
        buttons.Margin = new Thickness(8, 8, 8, 6);
        SetDock(buttons, Dock.Top);
        Children.Add(buttons);

        var list = new StackPanel { Margin = new Thickness(8, 0, 8, 8) };

        // The user's own markers come first, in groups that are switched like the sections below.
        Groups = new UserGroupsBox(custom);
        list.Children.Add(Groups);
        TextBlock theirs = PanelParts.SubHeader("Мітки карти");
        theirs.Margin = new Thickness(0, 10, 0, 0);
        list.Children.Add(theirs);
        foreach (IGrouping<string, MarkerCategory> section in markers.Categories.GroupBy(c => c.Section))
            list.Children.Add(BuildSection(section.Key, section.ToList()));
        Children.Add(PanelParts.Scroll(list));

        markers.Changed += Sync;
        Sync();
    }

    private UIElement BuildSection(string name, List<MarkerCategory> group)
    {
        var body = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 4) };
        foreach (MarkerCategory category in group)
        {
            var row = new CheckRow(category.Name, category.Enabled,
                on => markers.SetEnabled(new[] { category }, on),
                PanelParts.Badge(category), category.Count.ToString(CultureInfo.InvariantCulture), size: 14);
            rows.Add((row, category));
            body.Children.Add(row);
        }

        // The tick switches the whole section; the rest of the bar folds it open or shut.
        var tick = new Border
        {
            Width = 14, Height = 14, BorderThickness = new Thickness(1.5), Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand,
        };
        tick.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            markers.SetEnabled(group, !group.All(c => c.Enabled));
        };
        TextBlock count = Ui.Label("", 13, Ui.Dim);
        count.Margin = new Thickness(8, 0, 6, 0);
        TextBlock arrow = Ui.Label("▸", 14, Ui.Dim);

        var bar = new DockPanel();
        DockPanel.SetDock(tick, Dock.Left);
        DockPanel.SetDock(arrow, Dock.Right);
        DockPanel.SetDock(count, Dock.Right);
        bar.Children.Add(tick);
        bar.Children.Add(arrow);
        bar.Children.Add(count);
        bar.Children.Add(Ui.Label(name.ToUpperInvariant(), 15, bold: true));

        var head = new Border
        {
            Background = Ui.Cell, BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 3, 0, 0), Child = bar, Cursor = Cursors.Hand,
        };
        head.MouseEnter += (_, _) => head.Background = Ui.CellHover;
        head.MouseLeave += (_, _) => head.Background = Ui.Cell;
        head.MouseLeftButtonUp += (_, _) =>
        {
            bool open = body.Visibility != Visibility.Visible;
            body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            arrow.Text = open ? "▾" : "▸";
        };
        sections.Add((tick, count, group));

        var block = new StackPanel();
        block.Children.Add(head);
        block.Children.Add(body);
        return block;
    }

    private void SetAll(bool on) => markers.SetEnabled(markers.Categories, on);

    private void Sync()
    {
        foreach ((CheckRow row, MarkerCategory category) in rows) row.Value = category.Enabled;
        foreach ((Border tick, TextBlock count, List<MarkerCategory> group) in sections)
        {
            int on = group.Count(c => c.Enabled);
            count.Text = $"{on}/{group.Count}";
            // Full, partly or empty.
            tick.Background = on == group.Count ? Ui.Accent : on > 0 ? Ui.Dim : Brushes.Transparent;
            tick.BorderBrush = on == group.Count ? Ui.Accent : Ui.Dim;
        }
    }
}

/// <summary>
/// Lets a text box in one of the never-focused map panels take the keyboard for a moment:
/// the panel becomes an ordinary window, and the game gets the focus back afterwards.
/// </summary>
internal static class Typing
{
    /// <returns>Call it when the typing is over.</returns>
    public static Action Begin(TextBox box)
    {
        Window? window = Window.GetWindow(box);
        IntPtr hwnd = window is null ? IntPtr.Zero : new System.Windows.Interop.WindowInteropHelper(window).Handle;
        IntPtr before = Native.GetForegroundWindow();
        long ex = hwnd == IntPtr.Zero ? 0 : Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
        bool quiet = (ex & Native.WS_EX_NOACTIVATE) != 0;
        if (quiet)
        {
            Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(ex & ~(long)Native.WS_EX_NOACTIVATE));
            Native.SetForegroundWindow(hwnd);
            window!.Activate();
        }
        box.Focus();
        Keyboard.Focus(box);
        box.SelectAll();
        return () =>
        {
            if (!quiet) return;
            Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(ex));
            if (before != IntPtr.Zero && before != hwnd) Native.SetForegroundWindow(before);
        };
    }
}

/// <summary>
/// The user's marker groups, built like the map's own sections: the tick switches every marker
/// of a group, the bar folds it open to switch or delete markers one by one. The pencil renames
/// the group, "обрати" makes it the one new markers go into, the cross deletes it (asking once more).
/// </summary>
public sealed class UserGroupsBox : StackPanel
{
    private readonly UserMarkers custom;
    private readonly HashSet<UserGroup> open = new();
    private UserGroup? confirming, renaming;

    public UserGroupsBox(UserMarkers custom)
    {
        this.custom = custom;
        custom.Changed += Build;
        Build();
    }

    /// <summary>For snapshots: unfolds every group.</summary>
    public void UnfoldAll()
    {
        foreach (UserGroup g in custom.Groups) open.Add(g);
        Build();
    }

    private static Border Small(string text, Action onClick, bool accent = false)
    {
        Border button = Ui.Button(text, onClick, accent, size: 12);
        button.Padding = new Thickness(7, 2, 7, 2);
        button.Margin = new Thickness(3, 0, 0, 0);
        button.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(button, Dock.Right);
        return button;
    }

    private void Build()
    {
        Children.Clear();
        TextBlock title = PanelParts.SubHeader("Мої мітки");
        title.Margin = new Thickness(0, 2, 0, 0);
        Children.Add(title);

        foreach (UserGroup group in custom.Groups) Children.Add(BuildGroup(group));

        Border add = Ui.Button("+ Група", custom.AddGroup, size: 13);
        add.Margin = new Thickness(0, 5, 0, 0);
        Children.Add(add);

        TextBlock hint = Ui.Label("Права кнопка миші на карті ставить мітку в обрану групу.", 13, Ui.Dim);
        hint.TextWrapping = TextWrapping.Wrap;
        hint.TextTrimming = TextTrimming.None;
        hint.Margin = new Thickness(2, 5, 2, 0);
        Children.Add(hint);
    }

    private UIElement BuildGroup(UserGroup group)
    {
        bool active = ReferenceEquals(group, custom.Active), asking = ReferenceEquals(confirming, group);
        int shown = group.Markers.Count(m => !m.Hidden), all = group.Markers.Count;
        bool unfolded = open.Contains(group);

        // Full, partly or empty, as on the map's own sections.
        var tick = new Border
        {
            Width = 14, Height = 14, BorderThickness = new Thickness(1.5), Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand,
            Background = all > 0 && shown == all ? Ui.Accent : shown > 0 ? Ui.Dim : Brushes.Transparent,
            BorderBrush = all > 0 && shown == all ? Ui.Accent : Ui.Dim,
        };
        tick.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            custom.SetVisible(group, shown != all);
        };

        var bar = new DockPanel();
        DockPanel.SetDock(tick, Dock.Left);
        bar.Children.Add(tick);

        TextBlock arrow = Ui.Label(unfolded ? "▾" : "▸", 14, Ui.Dim);
        arrow.Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(arrow, Dock.Right);
        bar.Children.Add(arrow);

        Border remove = Small(asking ? "Точно?" : "✕", () =>
        {
            if (asking)
            {
                confirming = null;
                open.Remove(group);
                custom.RemoveGroup(group);
                return;
            }
            confirming = group;
            Build();
        });
        if (asking) remove.Background = Ui.Bad;
        bar.Children.Add(remove);

        Border pick = Small(active ? "Нові сюди" : "Обрати", () => custom.SetActive(group), accent: active);
        pick.MinWidth = 72;
        bar.Children.Add(pick);
        bar.Children.Add(Small("✎", () => { renaming = group; Build(); }));

        TextBlock count = Ui.Label($"{shown}/{all}", 13, Ui.Dim);
        count.Margin = new Thickness(8, 0, 4, 0);
        DockPanel.SetDock(count, Dock.Right);
        bar.Children.Add(count);

        if (ReferenceEquals(renaming, group)) bar.Children.Add(NameBox(group));
        else bar.Children.Add(Ui.Label(group.Name.ToUpperInvariant(), 15, bold: true));

        var head = new Border
        {
            Background = Ui.Cell, BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 3, 0, 0), Child = bar, Cursor = Cursors.Hand,
        };
        head.MouseEnter += (_, _) => head.Background = Ui.CellHover;
        head.MouseLeave += (_, _) => head.Background = Ui.Cell;
        head.MouseLeftButtonUp += (_, _) =>
        {
            if (renaming is not null) return; // a click into the name box is not a fold
            if (!open.Remove(group)) open.Add(group);
            Build();
        };

        var block = new StackPanel();
        block.Children.Add(head);
        if (!unfolded) return block;

        var body = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
        foreach (UserMarker marker in group.Markers)
        {
            var row = new DockPanel { LastChildFill = true };
            Border delete = Small("✕", () => custom.Remove(marker));
            delete.Margin = new Thickness(3, 2, 8, 2);
            row.Children.Add(delete);
            row.Children.Add(new CheckRow(
                $"{UserMarkers.Label(marker)} · {MapView.SectorCode(custom.Cfg, marker.X, marker.Y)}",
                !marker.Hidden, on => custom.SetVisible(marker, on),
                new Image { Source = UserIcons.Badge(marker.Icon, marker.Color), Width = 18, Height = 18 }, size: 14));
            body.Children.Add(row);
        }
        if (all == 0)
        {
            TextBlock empty = Ui.Label("Тут ще немає міток", 13, Ui.Dim);
            empty.Margin = new Thickness(30, 3, 8, 3);
            body.Children.Add(empty);
        }
        block.Children.Add(body);
        return block;
    }

    /// <summary>The group's name as a text box that takes the keyboard until Enter, Esc or a click elsewhere.</summary>
    private TextBox NameBox(UserGroup group)
    {
        var box = new TextBox
        {
            Text = group.Name, MaxLength = 40, FontFamily = Ui.Font, FontSize = 15,
            Background = Ui.PanelBg, Foreground = Ui.Text, CaretBrush = Ui.Text, BorderBrush = Ui.Accent,
            Padding = new Thickness(4, 1, 4, 1), VerticalAlignment = VerticalAlignment.Center,
        };
        Action? release = null;
        bool done = false;
        void Finish(bool keep)
        {
            if (done) return;
            done = true;
            renaming = null;
            string text = box.Text;
            release?.Invoke();
            string old = group.Name;
            if (keep) custom.Rename(group, text);
            if (!keep || group.Name == old) Build(); // a real rename has rebuilt the list already
        }
        box.Loaded += (_, _) => release = Typing.Begin(box);
        box.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            e.Handled = true;
            Finish(keep: e.Key == Key.Enter);
        };
        box.LostKeyboardFocus += (_, _) => Finish(keep: true);
        box.MouseLeftButtonUp += (_, e) => e.Handled = true;
        return box;
    }
}

/// <summary>Children laid out in one row of equal widths, with a small gap.</summary>
public sealed class UniformGridRow : System.Windows.Controls.Primitives.UniformGrid
{
    public UniformGridRow(params FrameworkElement[] children)
    {
        Rows = 1;
        for (int i = 0; i < children.Length; i++)
        {
            children[i].Margin = new Thickness(i == 0 ? 0 : 3, 0, i == children.Length - 1 ? 0 : 3, 0);
            Children.Add(children[i]);
        }
    }
}

/// <summary>Navigation: travel mode, the two ends of the route, its length and what lies nearby.</summary>
public sealed class NavPanel : StackPanel
{
    private readonly Services s;
    private readonly Segmented mode;
    private readonly TextBlock fromCode, fromCoords, toCode, toCoords, bigTime, bigDistance, hint, paceText;
    private readonly Border clear, summary, tripCard;
    private readonly StackPanel tripBody;
    private Trip? shownTrip;
    private readonly Grid bar;
    private readonly StackPanel legend, nearest;
    private DateTime lastNearest = DateTime.MinValue;

    public NavPanel(Services s)
    {
        this.s = s;
        Margin = new Thickness(8);

        mode = new Segmented(new[] { ("vehicle", "🚗  На машині"), ("walk", "🚶  Пішки") }, s.Cfg.NavMode, s.Nav.SetMode);
        Children.Add(mode);

        (Border fromCard, fromCode, fromCoords) = EndCard("A", Ui.Make(0xFF, 0x2F, 0x80, 0xFF), null);
        clear = Ui.Button("✕", s.Nav.ClearTarget, size: 13);
        clear.Padding = new Thickness(8, 2, 8, 2);
        (Border toCard, toCode, toCoords) = EndCard("B", Ui.Bad, clear);
        fromCard.Margin = new Thickness(0, 8, 0, 0);
        toCard.Margin = new Thickness(0, 3, 0, 0);
        Children.Add(fromCard);
        Children.Add(toCard);

        hint = Ui.Label("Права кнопка миші на карті відкриває меню: маршрут сюди або власна мітка. По мітці — рівно на неї.", 13, Ui.Dim);
        hint.TextWrapping = TextWrapping.Wrap;
        hint.TextTrimming = TextTrimming.None;
        hint.Margin = new Thickness(2, 6, 2, 0);
        Children.Add(hint);

        bigTime = Ui.Label("", 34, Ui.Text, bold: true);
        bigDistance = Ui.Label("", 19, Ui.Dim);
        bigDistance.Margin = new Thickness(10, 0, 0, 5);
        bigDistance.VerticalAlignment = VerticalAlignment.Bottom;
        var big = new StackPanel { Orientation = Orientation.Horizontal };
        big.Children.Add(bigTime);
        big.Children.Add(bigDistance);

        bar = new Grid { Height = 7, Margin = new Thickness(0, 4, 0, 6) };
        legend = new StackPanel { Orientation = Orientation.Horizontal };
        var summaryBody = new StackPanel();
        summaryBody.Children.Add(big);
        summaryBody.Children.Add(bar);
        summaryBody.Children.Add(legend);
        paceText = Ui.Label("", 13, Ui.Dim);
        paceText.Margin = new Thickness(0, 6, 0, 0);
        summaryBody.Children.Add(paceText);
        summary = new Border
        {
            Background = Ui.Cell, BorderBrush = Ui.Line, BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 6, 12, 10), Margin = new Thickness(0, 8, 0, 0), Child = summaryBody,
        };
        Children.Add(summary);

        // What the last trip came to; stays until the next target is set.
        tripBody = new StackPanel();
        tripCard = new Border
        {
            Background = Ui.Cell, BorderBrush = Ui.Good, BorderThickness = new Thickness(0, 4, 0, 0),
            Padding = new Thickness(12, 6, 12, 10), Margin = new Thickness(0, 8, 0, 0), Child = tripBody,
            Visibility = Visibility.Collapsed,
        };
        Children.Add(tripCard);

        Children.Add(PanelParts.SubHeader("Найближчі мітки"));
        nearest = new StackPanel();
        Children.Add(nearest);

        s.Nav.Changed += Refresh;
        s.Markers.Changed += () => { lastNearest = DateTime.MinValue; Refresh(); };
        s.Player.PlayerMoved += RefreshThrottled;
        Refresh();
    }

    private static (Border Card, TextBlock Code, TextBlock Coords) EndCard(string letter, Brush color, UIElement? right)
    {
        TextBlock mark = Ui.Label(letter, 14, Brushes.White, bold: true);
        mark.HorizontalAlignment = HorizontalAlignment.Center;
        var dot = new Grid { Width = 24, Height = 24, Margin = new Thickness(0, 0, 10, 0) };
        dot.Children.Add(new Ellipse { Fill = color });
        dot.Children.Add(mark);

        TextBlock code = Ui.Label("", 17, bold: true);
        TextBlock coords = Ui.Label("", 13, Ui.Dim);
        var text = new StackPanel();
        text.Children.Add(code);
        text.Children.Add(coords);

        var row = new DockPanel();
        DockPanel.SetDock(dot, Dock.Left);
        row.Children.Add(dot);
        if (right is FrameworkElement element)
        {
            element.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(element, Dock.Right);
            row.Children.Add(element);
        }
        row.Children.Add(text);
        var card = new Border
        {
            Background = Ui.Cell, BorderBrush = Ui.Line, BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 5, 8, 5), Child = row,
        };
        return (card, code, coords);
    }

    private DateTime lastRefresh = DateTime.MinValue;

    private void RefreshThrottled()
    {
        if (!IsVisible || (DateTime.UtcNow - lastRefresh).TotalSeconds < 1) return;
        Refresh();
    }

    private static string Coords(double x, double y) =>
        string.Create(CultureInfo.InvariantCulture, $"X {x:0} · Y {y:0}");

    public void Refresh()
    {
        lastRefresh = DateTime.UtcNow;
        Config cfg = s.Cfg;
        mode.Selected = cfg.NavMode;

        if (s.Player.HasFix)
        {
            fromCode.Text = "ВИ · " + MapView.SectorCode(cfg, s.Player.PlayerX, s.Player.PlayerY);
            fromCoords.Text = Coords(s.Player.PlayerX, s.Player.PlayerY);
        }
        else
        {
            fromCode.Text = "ВИ";
            fromCoords.Text = "чекаю координати з гри";
        }

        bool hasTarget = cfg.WaypointX is double && cfg.WaypointY is double;
        clear.Visibility = hasTarget ? Visibility.Visible : Visibility.Collapsed;
        hint.Visibility = hasTarget ? Visibility.Collapsed : Visibility.Visible;
        if (hasTarget)
        {
            toCode.Text = MapView.SectorCode(cfg, cfg.WaypointX!.Value, cfg.WaypointY!.Value);
            toCoords.Text = Coords(cfg.WaypointX.Value, cfg.WaypointY.Value);
        }
        else
        {
            toCode.Text = s.Nav.JustArrived ? "ВИ ПРИБУЛИ" : "ТОЧКУ НЕ ЗАДАНО";
            toCoords.Text = "";
        }

        RefreshSummary();
        RefreshTrip(hasTarget);
        if ((DateTime.UtcNow - lastNearest).TotalSeconds >= 3) RefreshNearest();
    }

    private void RefreshTrip(bool hasTarget)
    {
        Trip? trip = hasTarget ? null : s.Nav.LastTrip;
        tripCard.Visibility = trip is null ? Visibility.Collapsed : Visibility.Visible;
        if (trip is null || ReferenceEquals(trip, shownTrip)) { shownTrip = trip; return; }
        shownTrip = trip;

        tripBody.Children.Clear();
        tripBody.Children.Add(Ui.Label("ВИ ПРИБУЛИ", 24, Ui.Good, bold: true));
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 4, 0, 0) };
        foreach ((string name, string value) in new[]
        {
            ("Шлях", trip.DistanceText), ("Час", trip.TimeText),
            ("Середня швидкість", trip.AverageText), ("Найбільша", trip.MaxText),
        })
        {
            var cell = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
            cell.Children.Add(Ui.Label(name.ToUpperInvariant(), 12, Ui.Dim));
            cell.Children.Add(Ui.Label(value, 20, Ui.Text, bold: true));
            grid.Children.Add(cell);
        }
        tripBody.Children.Add(grid);
    }

    private void RefreshSummary()
    {
        if (s.Nav.Remaining is not (double metres, double seconds))
        {
            summary.Visibility = Visibility.Collapsed;
            return;
        }
        summary.Visibility = Visibility.Visible;
        bigTime.Text = Navigator.FormatTime(seconds);
        bigDistance.Text = MapView.FormatDistance(metres);
        paceText.Text = string.Create(CultureInfo.InvariantCulture,
            $"{(s.Nav.Moving ? "за вашою швидкістю зараз" : "за вашою звичною швидкістю")}: {s.Nav.PaceKmh:0} км/год");

        var parts = new List<(string Name, double Metres, Brush Color)>();
        Route? route = s.Nav.IsWalk ? null : s.Nav.Route;
        if (route is null)
        {
            string name = s.Nav.IsWalk ? "Напряму" : s.Nav.Calculating ? "Рахую маршрут…" : "Напряму";
            parts.Add((name, metres, Ui.OffRoad));
        }
        else
        {
            parts.Add(("Асфальт", route.MetresByKind[RoadGrid.Paved], Ui.Paved));
            parts.Add(("Ґрунтовка", route.MetresByKind[RoadGrid.Dirt], Ui.Dirt));
            parts.Add(("Бездоріжжя", route.MetresByKind[RoadGrid.Land] + route.MetresByKind[RoadGrid.Water], Ui.OffRoad));
            parts.RemoveAll(p => p.Metres < 1);
        }

        bar.Children.Clear();
        bar.ColumnDefinitions.Clear();
        legend.Children.Clear();
        for (int i = 0; i < parts.Count; i++)
        {
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(parts[i].Metres, 1), GridUnitType.Star) });
            var piece = new Border { Background = parts[i].Color, Margin = new Thickness(i == 0 ? 0 : 2, 0, 0, 0) };
            Grid.SetColumn(piece, i);
            bar.Children.Add(piece);

            var item = new StackPanel { Margin = new Thickness(0, 0, 18, 0) };
            item.Children.Add(new Border { Height = 2, Background = parts[i].Color, Margin = new Thickness(0, 0, 0, 3) });
            item.Children.Add(Ui.Label(parts[i].Name, 13, Ui.Dim));
            item.Children.Add(Ui.Label(MapView.FormatDistance(parts[i].Metres), 15, bold: true));
            legend.Children.Add(item);
        }
    }

    private void RefreshNearest()
    {
        lastNearest = DateTime.UtcNow;
        nearest.Children.Clear();
        if (!s.Player.HasFix)
        {
            nearest.Children.Add(Ui.Label("З'являться, коли гра передасть координати.", 13, Ui.Dim));
            return;
        }
        foreach ((MapMarker marker, double metres) in s.Markers.Nearest(s.Player.PlayerX, s.Player.PlayerY, 12))
        {
            TextBlock distance = Ui.Label(MapView.FormatDistance(metres), 13, Ui.Accent, bold: true);
            distance.Margin = new Thickness(8, 0, 0, 0);
            Image badge = PanelParts.Badge(marker.Category);
            badge.Margin = new Thickness(0, 0, 8, 0);

            var row = new DockPanel();
            DockPanel.SetDock(badge, Dock.Left);
            DockPanel.SetDock(distance, Dock.Right);
            row.Children.Add(badge);
            row.Children.Add(distance);
            row.Children.Add(Ui.Label(marker.Title ?? marker.Category.Name, 14));

            var item = new Border { Padding = new Thickness(8, 3, 8, 3), Background = Brushes.Transparent, Child = row, Cursor = Cursors.Hand };
            item.MouseEnter += (_, _) => item.Background = Ui.CellHover;
            item.MouseLeave += (_, _) => item.Background = Brushes.Transparent;
            item.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                s.Nav.SetTarget(marker.X, marker.Y);
            };
            nearest.Children.Add(item);
        }
    }
}

/// <summary>Every setting that is worth changing without opening config.json.</summary>
public sealed class SettingsPanel : StackPanel
{
    private readonly Services s;
    private readonly TextBlock updateStatus;
    private readonly Border updateButton;

    public SettingsPanel(Services s)
    {
        this.s = s;
        Config cfg = s.Cfg;
        Margin = new Thickness(0, 0, 0, 12);

        Children.Add(PanelParts.SubHeader("Мінікарта"));
        Children.Add(new SliderRow("Розмір", 180, 600, cfg.WindowSize, 10, v => $"{v:0} px", v => Set(() => cfg.WindowSize = v)));
        Children.Add(new SliderRow("Непрозорість", 0.3, 1, cfg.Opacity, 0.05, v => $"{v * 100:0}%", v => Set(() => cfg.Opacity = v)));
        Children.Add(new SliderRow("Огляд", 200, 5000, cfg.ViewMeters, 50, v => $"{v:0} м", v => Set(() => cfg.ViewMeters = v)));
        Children.Add(new CheckRow("Кругла", cfg.Round, on => Set(() => cfg.Round = on)));
        Children.Add(new CheckRow("Обертати карту за поглядом (стрілка завжди вгору)", cfg.RotateMinimap, on => Set(() => cfg.RotateMinimap = on)));
        Children.Add(new CheckRow("Показувати мітки", cfg.MarkersOnMinimap, on => Set(() => cfg.MarkersOnMinimap = on)));
        Children.Add(new CheckRow("Ховати в інвентарі та меню гри", cfg.HideWhenCursorVisible, on => Set(() => cfg.HideWhenCursorVisible = on)));
        Children.Add(new CheckRow("Малювати процесором (без лагів у грі)", cfg.SoftwareRendering, on => Set(() =>
        {
            cfg.SoftwareRendering = on;
            RenderOptions.ProcessRenderMode = on ? System.Windows.Interop.RenderMode.SoftwareOnly : System.Windows.Interop.RenderMode.Default;
        })));
        Border move = Ui.Button("Пересунути мінікарту", () => s.MoveMinimap());
        move.Margin = new Thickness(8, 6, 8, 0);
        Children.Add(move);

        Children.Add(PanelParts.SubHeader("Відстеження"));
        Children.Add(new SliderRow("Опитування координат", 150, 1000, cfg.IntervalMs, 50, v => $"{v:0} мс", v => Set(() => cfg.IntervalMs = (int)v)));
        Children.Add(KeyRow("Копіювання координат у SCUM", () => cfg.CopyKeyVk, vk => cfg.CopyKeyVk = vk));
        Children.Add(KeyRow("Карта у SCUM", () => cfg.MapKeyVk, vk => cfg.MapKeyVk = vk));
        Children.Add(KeyRow("Чат у SCUM", () => cfg.ChatKeyVk, vk => cfg.ChatKeyVk = vk));
        Children.Add(new CheckRow("Замінювати ігрову карту своєю", cfg.FullMapEnabled, on => Set(() => cfg.FullMapEnabled = on)));
        Children.Add(new CheckRow("На повному віддаленні — карта гри з мітками", cfg.GameMapWhenZoomedOut, on => Set(() => cfg.GameMapWhenZoomedOut = on)));

        Children.Add(PanelParts.SubHeader("Маршрут"));
        Children.Add(new CheckRow("Знімати точку, коли прибули", cfg.ClearTargetOnArrival, on => Set(() => cfg.ClearTargetOnArrival = on)));
        TextBlock paceNote = Ui.Label("Час рахується за вашою справжньою швидкістю: поки рухаєтесь — за поточною, "
            + "коли стоїте — за звичною для обраного режиму. Програма вимірює її сама.", 13, Ui.Dim);
        paceNote.TextWrapping = TextWrapping.Wrap;
        paceNote.TextTrimming = TextTrimming.None;
        paceNote.Margin = new Thickness(8, 0, 8, 2);
        Children.Add(paceNote);
        TextBlock learned = Ui.Label(string.Create(CultureInfo.InvariantCulture,
            $"Звична швидкість: пішки {(cfg.LearnedWalkKmh > 0 ? $"{cfg.LearnedWalkKmh:0} км/год" : "ще не виміряно")}, "
            + $"на машині {(cfg.LearnedDriveKmh > 0 ? $"{cfg.LearnedDriveKmh:0} км/год" : "ще не виміряно")}"), 13);
        learned.TextWrapping = TextWrapping.Wrap;
        learned.TextTrimming = TextTrimming.None;
        learned.Margin = new Thickness(8, 2, 8, 0);
        Children.Add(learned);
        Border forget = Ui.Button("Виміряти заново", () =>
        {
            cfg.LearnedWalkKmh = cfg.LearnedDriveKmh = 0;
            learned.Text = "Звична швидкість: пішки ще не виміряно, на машині ще не виміряно";
            s.SettingsChanged();
        }, size: 13);
        forget.Margin = new Thickness(8, 6, 8, 0);
        Children.Add(forget);

        Children.Add(PanelParts.SubHeader("Оновлення"));
        TextBlock version = Ui.Label($"Версія {Updater.Current}", 14, Ui.Dim);
        version.Margin = new Thickness(8, 0, 8, 0);
        Children.Add(version);
        updateStatus = Ui.Label("", 14);
        updateStatus.Margin = new Thickness(8, 2, 8, 4);
        updateStatus.TextWrapping = TextWrapping.Wrap;
        updateStatus.TextTrimming = TextTrimming.None;
        Children.Add(updateStatus);
        Children.Add(new CheckRow("Перевіряти під час запуску", cfg.AutoCheckUpdates, on => Set(() => cfg.AutoCheckUpdates = on)));
        Border check = Ui.Button("Перевірити оновлення", () => _ = s.Updater.CheckAsync());
        check.Margin = new Thickness(8, 6, 8, 0);
        Children.Add(check);
        updateButton = Ui.Button("Оновити", Install, accent: true);
        updateButton.Margin = new Thickness(8, 6, 8, 0);
        Children.Add(updateButton);

        Children.Add(PanelParts.SubHeader("Клавіші"));
        Children.Add(KeyRow("Показати / сховати мінікарту", () => cfg.HotkeyToggle, v => cfg.HotkeyToggle = v, combo: true));
        Children.Add(KeyRow("Пересунути мінікарту", () => cfg.HotkeyMove, v => cfg.HotkeyMove = v, combo: true));
        Children.Add(KeyRow("Наблизити мінікарту", () => cfg.HotkeyZoomIn, v => cfg.HotkeyZoomIn = v, combo: true));
        Children.Add(KeyRow("Віддалити мінікарту", () => cfg.HotkeyZoomOut, v => cfg.HotkeyZoomOut = v, combo: true));
        foreach (string line in new[]
        {
            "Клацніть кнопку й натисніть нове сполучення; Esc — скасувати.",
            "На карті: ліва кнопка — рух, колесо — масштаб,",
            "права — меню (маршрут, своя мітка), середня — до себе",
        })
        {
            TextBlock text = Ui.Label(line, 13, Ui.Dim);
            text.Margin = new Thickness(8, 1, 8, 1);
            Children.Add(text);
        }

        s.Updater.Changed += SyncUpdate;
        SyncUpdate();
    }

    private void Set(Action change)
    {
        change();
        s.SettingsChanged();
    }

    private async void Install()
    {
        if (await s.Updater.DownloadAndApplyAsync()) s.Quit();
    }

    private void SyncUpdate()
    {
        updateStatus.Text = s.Updater.Status.Length > 0 ? s.Updater.Status
            : Updater.IsValidRepo(s.Updater.Repo) ? "Ще не перевіряв" : "Репозиторій оновлень не задано";
        updateButton.Visibility = s.Updater.UpdateAvailable && !s.Updater.Busy ? Visibility.Visible : Visibility.Collapsed;
        if (s.Updater.Latest is not null && updateButton.Child is TextBlock label)
            label.Text = $"ОНОВИТИ ДО {s.Updater.Latest}";
    }

    /// <summary>A key binding: click the button, then press the key.</summary>
    /// <param name="combo">A global hotkey with its modifiers (Ctrl+Alt+M) rather than a single game key.</param>
    private UIElement KeyRow(string label, Func<int> get, Action<int> set, bool combo = false)
    {
        string Name() => (combo ? PanelParts.HotkeyName(get()) : PanelParts.KeyName(get())).ToUpperInvariant();
        Border? button = null;
        button = Ui.Button(Name(), () =>
        {
            ((TextBlock)button!.Child).Text = "НАТИСНІТЬ КЛАВІШУ…";
            Action<int> taken = code =>
            {
                if (code != 0 && code != 0x1B) set(code); // Esc cancels
                ((TextBlock)button.Child).Text = Name();
                s.SettingsChanged();
            };
            if (combo) s.CaptureHotkey(taken);
            else s.CaptureKey(taken);
        }, size: 13);
        button.Padding = new Thickness(8, 2, 8, 2);
        button.MinWidth = 96;

        var row = new DockPanel { Margin = new Thickness(8, 3, 8, 3) };
        DockPanel.SetDock(button, Dock.Right);
        row.Children.Add(button);
        row.Children.Add(Ui.Label(label, 14));
        return row;
    }
}

/// <summary>Right panel of the full map: navigation, the group and settings behind three tabs.</summary>
public sealed class MenuPanel : DockPanel
{
    public MenuPanel(Services s)
    {
        LastChildFill = true;
        var nav = new NavPanel(s);
        var party = new PartyPanel(s) { Visibility = Visibility.Collapsed };
        var settings = new SettingsPanel(s) { Visibility = Visibility.Collapsed };
        var pages = new Grid();
        pages.Children.Add(nav);
        pages.Children.Add(party);
        pages.Children.Add(settings);

        Border header = Ui.Header("Навігатор");
        var tabs = new Segmented(new[] { ("nav", "Маршрут"), ("party", "Група"), ("settings", "Налаштування") }, "nav", key =>
        {
            nav.Visibility = key == "nav" ? Visibility.Visible : Visibility.Collapsed;
            party.Visibility = key == "party" ? Visibility.Visible : Visibility.Collapsed;
            settings.Visibility = key == "settings" ? Visibility.Visible : Visibility.Collapsed;
            ((TextBlock)((Grid)header.Child).Children[0]).Text = key switch { "nav" => "НАВІГАТОР", "party" => "ГРУПА", _ => "НАЛАШТУВАННЯ" };
            if (key == "nav") nav.Refresh();
        });
        tabs.Margin = new Thickness(8, 8, 8, 0);

        SetDock(header, Dock.Top);
        SetDock(tabs, Dock.Top);
        Children.Add(header);
        Children.Add(tabs);
        Children.Add(PanelParts.Scroll(pages));
    }
}
/// <summary>
/// A text box that also works in the never-focused map panels: the first click hands it the
/// keyboard (see Typing), Enter, Esc or a click elsewhere takes the text and gives the keyboard back.
/// </summary>
internal sealed class TextField : TextBox
{
    private readonly Action<string> commit;
    private Action? release;

    /// <summary>Called after the text was taken because Enter was pressed.</summary>
    public Action? Entered { get; set; }

    public TextField(string text, int maxLength, Action<string> commit, double size = 16)
    {
        this.commit = commit;
        Text = text;
        MaxLength = maxLength;
        FontFamily = Ui.Font;
        FontSize = size;
        Background = Ui.Cell;
        Foreground = Ui.Text;
        CaretBrush = Ui.Text;
        BorderBrush = Ui.Line;
        Padding = new Thickness(6, 3, 6, 3);
        VerticalContentAlignment = VerticalAlignment.Center;

        PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (release is not null) return; // already typing: the click places the caret
            release = Typing.Begin(this);
            e.Handled = true;
        };
        GotKeyboardFocus += (_, _) => BorderBrush = Ui.Accent;
        LostKeyboardFocus += (_, _) => Finish();
        KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            e.Handled = true;
            Finish();
            if (e.Key == Key.Enter) Entered?.Invoke();
        };
    }

    public void Finish()
    {
        Action? done = release;
        release = null;
        BorderBrush = Ui.Line;
        commit(Text);
        done?.Invoke();
    }
}

/// <summary>
/// The group: make one or join one by its code, see who is in it and how far away they are,
/// and choose the name and arrow colour the others see.
/// </summary>
public sealed class PartyPanel : StackPanel
{
    private readonly Services s;
    private readonly Party party;
    private readonly StackPanel body = new(), list = new();
    private readonly List<Border> swatches = new();
    private string typedCode = "";
    private bool rebuildQueued;
    private DateTime lastList = DateTime.MinValue;

    public PartyPanel(Services s)
    {
        this.s = s;
        party = s.Party;
        Margin = new Thickness(8, 8, 8, 12);
        Children.Add(body);
        Children.Add(BuildProfile());

        // Not at once: the change may come from one of this panel's own text boxes losing the keyboard.
        party.Changed += () =>
        {
            if (rebuildQueued) return;
            rebuildQueued = true;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Normal, () => { rebuildQueued = false; Build(); });
        };
        party.Moved += () =>
        {
            if (!IsVisible || (DateTime.UtcNow - lastList).TotalSeconds < 1) return;
            BuildList();
        };
        IsVisibleChanged += (_, _) => { if (IsVisible) BuildList(); };
        Build();
    }

    private static TextBlock Note(string text, Brush? brush = null)
    {
        TextBlock note = Ui.Label(text, 13, brush ?? Ui.Dim);
        note.TextWrapping = TextWrapping.Wrap;
        note.TextTrimming = TextTrimming.None;
        note.Margin = new Thickness(2, 4, 2, 4);
        return note;
    }

    private static TextBlock Title(string text)
    {
        TextBlock title = PanelParts.SubHeader(text);
        title.Margin = new Thickness(0, 12, 0, 4);
        return title;
    }

    /// <summary>For snapshots: redraws at once instead of on the next turn of the dispatcher.</summary>
    public void Build()
    {
        body.Children.Clear();
        if (party.Code is string code) BuildGroup(code);
        else BuildEntrance();
    }

    /// <summary>Not in a group: make one, or type a friend's code.</summary>
    private void BuildEntrance()
    {
        body.Children.Add(Note("Створіть групу й надішліть друзям її код — або введіть код, який надіслали вам. "
            + "Усі в групі бачать одне одного на мінікарті та на повній карті."));

        Border create = Ui.Button(party.Busy ? "Створюю…" : "Створити групу", () => _ = party.CreateAsync(), accent: true);
        create.Margin = new Thickness(0, 6, 0, 0);
        body.Children.Add(create);

        body.Children.Add(Title("Приєднатись за кодом"));
        var box = new TextField(typedCode, 12, text => typedCode = text, size: 20) { CharacterCasing = CharacterCasing.Upper };
        void Join()
        {
            box.Finish();
            party.Join(typedCode);
        }
        box.Entered = Join;
        Border join = Ui.Button("Приєднатись", Join);
        join.Margin = new Thickness(6, 0, 0, 0);
        var row = new DockPanel();
        DockPanel.SetDock(join, Dock.Right);
        row.Children.Add(join);
        row.Children.Add(box);
        body.Children.Add(row);

        if (party.Error.Length > 0) body.Children.Add(Note(party.Error, Ui.Bad));
    }

    /// <summary>In a group: its code to pass on, the connection, who is here.</summary>
    private void BuildGroup(string code)
    {
        body.Children.Add(Title("Код групи"));
        TextBlock big = Ui.Label(code, 34, Ui.Accent, bold: true);
        Border? copy = null;
        copy = Ui.Button("Копіювати", () =>
        {
            try
            {
                Clipboard.SetDataObject(code, copy: true);
                ((TextBlock)copy!.Child).Text = "СКОПІЙОВАНО";
            }
            catch (System.Runtime.InteropServices.COMException) { /* clipboard busy: the code is on screen anyway */ }
        }, size: 13);
        copy.VerticalAlignment = VerticalAlignment.Center;
        var top = new DockPanel();
        DockPanel.SetDock(copy, Dock.Right);
        top.Children.Add(copy);
        top.Children.Add(big);
        body.Children.Add(top);

        (string text, Brush brush) = party.State switch
        {
            PartyState.Online => ("● З'єднано", Ui.Good),
            PartyState.Reconnecting => ("● Зв'язок втрачено, з'єднуюсь знову…", Ui.Accent),
            PartyState.Failed => ("● " + party.Error, Ui.Bad),
            _ => ("● З'єднуюсь…", Ui.Accent),
        };
        body.Children.Add(Note(text, brush));

        var share = new CheckRow("Показувати групі, де я", s.Cfg.PartyShare, party.SetSharing);
        share.Margin = new Thickness(-8, 2, -8, 0);
        body.Children.Add(share);
        var routes = new CheckRow("Показувати маршрути друзів", s.Cfg.PartyRoutes, on =>
        {
            s.Cfg.PartyRoutes = on;
            s.Cfg.Save();
            party.RoutesSettingChanged();
        });
        routes.Margin = new Thickness(-8, 0, -8, 0);
        body.Children.Add(routes);

        body.Children.Add(list);
        BuildList();

        Border leave = Ui.Button("Вийти з групи", party.Leave);
        leave.Margin = new Thickness(0, 10, 0, 0);
        body.Children.Add(leave);
    }

    private void BuildList()
    {
        lastList = DateTime.UtcNow;
        list.Children.Clear();
        if (party.Code is null) return;
        list.Children.Add(Title($"Учасники · {party.Members.Count + 1}"));
        list.Children.Add(Row(Party.ColorOf(s.Cfg.PartyColor), s.Cfg.PartyName + " (ви)",
            s.Cfg.PartyShare ? "" : "позицію приховано", null));

        foreach (PartyMember m in party.Members)
        {
            string where = !m.HasPosition ? "без позиції"
                : party.IsStale(m) ? "немає сигналу"
                : MapView.SectorCode(s.Cfg, m.X, m.Y) + (s.Player.HasFix
                    ? " · " + MapView.FormatDistance(Math.Sqrt(Math.Pow(m.X - s.Player.PlayerX, 2) + Math.Pow(m.Y - s.Player.PlayerY, 2)) / 100)
                    : "");
            // Where they are heading, when they have set a target.
            if (m.HasPosition && m.TargetX is double tx && m.TargetY is double ty) where += " → " + MapView.SectorCode(s.Cfg, tx, ty);
            list.Children.Add(Row(Party.ColorOf(m.Color), m.Name, where,
                m.HasPosition ? () => s.Nav.SetTarget(m.X, m.Y) : null));
        }
        if (party.Members.Count == 0 && party.State == PartyState.Online)
            list.Children.Add(Note("Поки що тут лише ви. Надішліть друзям код групи."));
        else if (party.Members.Count > 0)
            list.Children.Add(Note("Клацніть учасника, щоб прокласти маршрут туди, де він зараз."));
    }

    private static UIElement Row(Brush color, string name, string right, Action? onClick)
    {
        var dot = new Ellipse
        {
            Width = 12, Height = 12, Fill = color, Stroke = Brushes.Black, StrokeThickness = 1,
            Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        TextBlock where = Ui.Label(right, 13, Ui.Accent, bold: true);
        where.Margin = new Thickness(8, 0, 0, 0);
        var row = new DockPanel();
        DockPanel.SetDock(dot, Dock.Left);
        DockPanel.SetDock(where, Dock.Right);
        row.Children.Add(dot);
        row.Children.Add(where);
        row.Children.Add(Ui.Label(name, 15));

        var item = new Border { Padding = new Thickness(8, 4, 8, 4), Background = Brushes.Transparent, Child = row };
        if (onClick is null) return item;
        item.Cursor = Cursors.Hand;
        item.MouseEnter += (_, _) => item.Background = Ui.CellHover;
        item.MouseLeave += (_, _) => item.Background = Brushes.Transparent;
        item.MouseLeftButtonUp += (_, e) => { e.Handled = true; onClick(); };
        return item;
    }

    /// <summary>The name and colour the others see. Built once, so typing a name survives the list changing.</summary>
    private UIElement BuildProfile()
    {
        var profile = new StackPanel();
        profile.Children.Add(Title("Ваше ім'я в групі"));
        profile.Children.Add(new TextField(s.Cfg.PartyName, 24, text =>
        {
            text = text.Trim();
            if (text.Length == 0 || text == s.Cfg.PartyName) return;
            s.Cfg.PartyName = text;
            s.Cfg.Save();
            party.Rejoin(); // the group learns a name when its owner comes in
            BuildList();
        }));

        profile.Children.Add(Title("Колір вашої стрілки для інших"));
        var colours = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 };
        for (int i = 0; i < Party.Colors.Length; i++)
        {
            int index = i;
            var swatch = new Border { Height = 20, Margin = new Thickness(2), Background = Party.Colors[i], Cursor = Cursors.Hand };
            swatch.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (s.Cfg.PartyColor == index) return;
                s.Cfg.PartyColor = index;
                s.Cfg.Save();
                PaintSwatches();
                party.Rejoin();
                BuildList();
            };
            swatches.Add(swatch);
            colours.Children.Add(swatch);
        }
        PaintSwatches();
        profile.Children.Add(colours);
        return profile;
    }

    private void PaintSwatches()
    {
        for (int i = 0; i < swatches.Count; i++)
        {
            bool mine = i == s.Cfg.PartyColor;
            swatches[i].BorderBrush = mine ? Brushes.White : Ui.Line;
            swatches[i].BorderThickness = new Thickness(mine ? 2.5 : 1);
        }
    }
}
