using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace ScumMap;

/// <summary>
/// Look and feel borrowed from SCUM's own screens: flat dark panels, light grey
/// header bars with dark condensed capitals, thin grey lines and a yellow accent.
/// </summary>
public static class Ui
{
    public static readonly FontFamily Font = new("Bahnschrift, Segoe UI");

    public static readonly Brush PanelBg = Make(0xEB, 0x12, 0x13, 0x14);
    public static readonly Brush Cell = Make(0xFF, 0x22, 0x23, 0x25);
    public static readonly Brush CellHover = Make(0xFF, 0x33, 0x35, 0x38);
    public static readonly Brush HeaderBg = Make(0xFF, 0xD6, 0xD6, 0xD6);
    public static readonly Brush HeaderText = Make(0xFF, 0x12, 0x12, 0x12);
    public static readonly Brush Text = Make(0xFF, 0xE8, 0xE8, 0xE8);
    public static readonly Brush Dim = Make(0xFF, 0x9C, 0x9C, 0x9C);
    public static readonly Brush Line = Make(0xFF, 0x4A, 0x4C, 0x50);
    public static readonly Brush Accent = Make(0xFF, 0xE8, 0xB9, 0x23);
    public static readonly Brush Good = Make(0xFF, 0x4C, 0xC2, 0x4C);
    public static readonly Brush Bad = Make(0xFF, 0xE5, 0x39, 0x35);
    public static readonly Brush Paved = Make(0xFF, 0xE8, 0xB9, 0x23);
    public static readonly Brush Dirt = Make(0xFF, 0xC8, 0xC8, 0xC8);
    public static readonly Brush OffRoad = Make(0xFF, 0x7F, 0xA8, 0x6A);

    public static Brush Make(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    public static TextBlock Label(string text, double size = 15, Brush? brush = null, bool bold = false)
    {
        return new TextBlock
        {
            Text = text,
            FontFamily = Font,
            FontStretch = FontStretches.Condensed,
            FontSize = size,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = brush ?? Text,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
    }

    /// <summary>The light bar with dark capitals that tops every SCUM panel.</summary>
    public static Border Header(string text, UIElement? right = null)
    {
        var grid = new Grid();
        grid.Children.Add(Label(text.ToUpperInvariant(), 19, HeaderText, bold: true));
        if (right is FrameworkElement element)
        {
            element.HorizontalAlignment = HorizontalAlignment.Right;
            grid.Children.Add(element);
        }
        return new Border { Background = HeaderBg, Padding = new Thickness(10, 3, 8, 3), Child = grid };
    }

    public static Border Button(string text, Action onClick, bool accent = false, double size = 15)
    {
        Brush normal = accent ? Accent : Cell;
        TextBlock label = Label(text.ToUpperInvariant(), size, accent ? HeaderText : Text, bold: true);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        var button = new Border
        {
            Background = normal,
            BorderBrush = Line,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 5, 12, 5),
            Child = label,
            Cursor = Cursors.Hand,
        };
        button.MouseEnter += (_, _) => button.Background = accent ? Brushes.White : CellHover;
        button.MouseLeave += (_, _) => button.Background = normal;
        button.MouseLeftButtonUp += (_, e) => { e.Handled = true; onClick(); };
        return button;
    }

    public static Border Divider() =>
        new() { Height = 1, Background = Line, Margin = new Thickness(0, 8, 0, 8) };

    /// <summary>A panel body: dark, translucent, with the usual inner margin.</summary>
    public static Border Panel(UIElement child) =>
        new() { Background = PanelBg, BorderBrush = Line, BorderThickness = new Thickness(1), Child = child };
}

/// <summary>A row with a square tick box, SCUM-style: yellow when on.</summary>
public sealed class CheckRow : Border
{
    private readonly Border box;
    private readonly Action<bool> changed;
    private bool value;
    private TextBlock? rightText;

    /// <summary>The dim text at the right edge (a count), if the row was made with one.</summary>
    public string Right { set { if (rightText is not null) rightText.Text = value; } }

    public CheckRow(string label, bool value, Action<bool> changed, UIElement? icon = null, string? right = null, double size = 15)
    {
        this.changed = changed;
        this.value = value;

        box = new Border
        {
            Width = 14, Height = 14, BorderBrush = Ui.Dim, BorderThickness = new Thickness(1.5),
            Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(box, Dock.Left);
        row.Children.Add(box);
        if (right is not null)
        {
            TextBlock count = rightText = Ui.Label(right, size - 2, Ui.Dim);
            count.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(count, Dock.Right);
            row.Children.Add(count);
        }
        if (icon is FrameworkElement element)
        {
            element.Margin = new Thickness(0, 0, 7, 0);
            element.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(element, Dock.Left);
            row.Children.Add(element);
        }
        row.Children.Add(Ui.Label(label, size));

        Child = row;
        Padding = new Thickness(8, 3, 8, 3);
        Background = Brushes.Transparent;
        Cursor = Cursors.Hand;
        MouseEnter += (_, _) => Background = Ui.CellHover;
        MouseLeave += (_, _) => Background = Brushes.Transparent;
        MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            Value = !Value;
            this.changed(Value);
        };
        Paint();
    }

    /// <summary>Setting this does not raise the change callback.</summary>
    public bool Value
    {
        get => value;
        set { this.value = value; Paint(); }
    }

    private void Paint()
    {
        box.Background = value ? Ui.Accent : Brushes.Transparent;
        box.BorderBrush = value ? Ui.Accent : Ui.Dim;
    }
}

/// <summary>A flat slider: a thin track, a yellow fill and a block for a thumb.</summary>
public sealed class SliderBar : FrameworkElement
{
    private readonly double min, max, step;
    private readonly Action<double> changed;
    private double value;

    public SliderBar(double min, double max, double value, double step, Action<double> changed)
    {
        this.min = min;
        this.max = max;
        this.step = step;
        this.changed = changed;
        this.value = Math.Clamp(value, min, max);
        Height = 20;
        Cursor = Cursors.Hand;
    }

    public double Value => value;

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, mid = ActualHeight / 2;
        double x = w <= 12 ? 0 : 6 + (value - min) / (max - min) * (w - 12);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, ActualHeight)); // whole strip takes the mouse
        dc.DrawRectangle(Ui.Line, null, new Rect(0, mid - 2, w, 4));
        dc.DrawRectangle(Ui.Accent, null, new Rect(0, mid - 2, x, 4));
        dc.DrawRectangle(Ui.Text, null, new Rect(x - 5, mid - 8, 10, 16));
    }

    private void SetFromMouse(MouseEventArgs e)
    {
        if (ActualWidth <= 12) return;
        double t = Math.Clamp((e.GetPosition(this).X - 6) / (ActualWidth - 12), 0, 1);
        double next = Math.Clamp(Math.Round((min + t * (max - min)) / step) * step, min, max);
        if (next == value) return;
        value = next;
        InvalidateVisual();
        changed(value);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        CaptureMouse();
        SetFromMouse(e);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured) SetFromMouse(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();
}

/// <summary>A labelled slider with its current value written on the right.</summary>
public sealed class SliderRow : StackPanel
{
    public SliderRow(string label, double min, double max, double value, double step,
        Func<double, string> format, Action<double> changed)
    {
        Margin = new Thickness(8, 4, 8, 4);
        TextBlock valueText = Ui.Label(format(Math.Clamp(value, min, max)), 14, Ui.Accent, bold: true);
        valueText.HorizontalAlignment = HorizontalAlignment.Right;
        var top = new Grid();
        top.Children.Add(Ui.Label(label, 14));
        top.Children.Add(valueText);
        Children.Add(top);
        Children.Add(new SliderBar(min, max, value, step, v =>
        {
            valueText.Text = format(v);
            changed(v);
        }));
    }
}

/// <summary>A row of mutually exclusive options; the chosen one is lit.</summary>
public sealed class Segmented : UniformGrid
{
    private readonly List<(Border Cell, TextBlock Label, string Key)> cells = new();
    private readonly Action<string> changed;

    public Segmented((string Key, string Text)[] options, string selected, Action<string> changed)
    {
        this.changed = changed;
        Rows = 1;
        foreach ((string key, string text) in options)
        {
            TextBlock label = Ui.Label(text.ToUpperInvariant(), 15, bold: true);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var cell = new Border
            {
                BorderBrush = Ui.Line, BorderThickness = new Thickness(1),
                Padding = new Thickness(6, 6, 6, 6), Child = label, Cursor = Cursors.Hand,
            };
            cell.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (Selected == key) return;
                Selected = key;
                this.changed(key);
            };
            cells.Add((cell, label, key));
            Children.Add(cell);
        }
        selectedKey = selected;
        Paint();
    }

    private string selectedKey;

    /// <summary>Setting this does not raise the change callback.</summary>
    public string Selected
    {
        get => selectedKey;
        set { selectedKey = value; Paint(); }
    }

    private void Paint()
    {
        foreach ((Border cell, TextBlock label, string key) in cells)
        {
            bool on = key == selectedKey;
            cell.Background = on ? Ui.HeaderBg : Ui.Cell;
            label.Foreground = on ? Ui.HeaderText : Ui.Dim;
        }
    }
}
