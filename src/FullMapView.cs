using System;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using FormattedText = System.Windows.Media.FormattedText;
using System.Windows.Media;

namespace ScumMap;

/// <summary>The full-screen map: drag to pan, wheel to zoom, middle-click to centre on the player.</summary>
public sealed class FullMapView : FrameworkElement
{
    private readonly Config cfg;
    private readonly MapLayers layers;
    private readonly MapView player;

    private double centreX, centreY; // world point at the middle of the screen
    private double ppu;              // screen pixels per world unit
    private Point? dragFrom;
    private Point mouse;
    private bool mouseInside;

    private static readonly Brush Backdrop = new SolidColorBrush(Color.FromRgb(0x10, 0x13, 0x15));
    private static readonly Pen GridPen = MapView.FrozenPen(Color.FromArgb(0x90, 0, 0, 0), 1.5);

    private readonly MarkerStore markers;
    private MapMarker? hovered;

    private readonly Navigator nav;

    public FullMapView(Config cfg, MapLayers layers, MapView player, MarkerStore markers, Navigator nav)
    {
        this.nav = nav;
        nav.Changed += Refresh;
        this.cfg = cfg;
        this.layers = layers;
        this.player = player;
        this.markers = markers;
        markers.Changed += Refresh;
        Backdrop.Freeze();
        Focusable = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);

        layers.TileLoaded += Refresh;
        player.PlayerMoved += Refresh;
    }

    private void Refresh()
    {
        if (IsVisible) InvalidateVisual();
    }

    private double MapUnits => Math.Abs(cfg.WorldRightX - cfg.WorldLeftX);
    private double SignX => Math.Sign(cfg.WorldRightX - cfg.WorldLeftX);
    private double SignY => Math.Sign(cfg.WorldBottomY - cfg.WorldTopY);
    // The scale at which the map exactly covers the window (its longer side, if it is not square).
    private double FitPpu => Math.Max(ActualWidth, ActualHeight) / MapUnits;

    /// <summary>Shows the whole island, as the game's own map does when it opens.</summary>
    public void Fit()
    {
        ppu = FitPpu;
        centreX = (cfg.WorldLeftX + cfg.WorldRightX) / 2;
        centreY = (cfg.WorldTopY + cfg.WorldBottomY) / 2;
        InvalidateVisual();
    }

    /// <summary>Centres on the player and magnifies the fitted view by the given factor.</summary>
    public void ZoomAtPlayer(double factor)
    {
        ppu = Math.Clamp(FitPpu * factor, FitPpu, 1 / 40.0);
        if (player.HasFix) { centreX = player.PlayerX; centreY = player.PlayerY; }
        ClampCentre();
        InvalidateVisual();
    }

    private Point ToScreen(double wx, double wy) =>
        new(ActualWidth / 2 + (wx - centreX) * SignX * ppu, ActualHeight / 2 + (wy - centreY) * SignY * ppu);

    private (double X, double Y) ToWorld(Point p) =>
        (centreX + (p.X - ActualWidth / 2) / (SignX * ppu), centreY + (p.Y - ActualHeight / 2) / (SignY * ppu));

    /// <summary>Keeps the view inside the map, so no empty border ever shows.</summary>
    private void ClampCentre()
    {
        if (ppu <= 0) return;
        centreX = ClampAxis(centreX, cfg.WorldLeftX, cfg.WorldRightX, ActualWidth / 2 / ppu);
        centreY = ClampAxis(centreY, cfg.WorldTopY, cfg.WorldBottomY, ActualHeight / 2 / ppu);
    }

    private static double ClampAxis(double centre, double edgeA, double edgeB, double halfView)
    {
        double min = Math.Min(edgeA, edgeB) + halfView, max = Math.Max(edgeA, edgeB) - halfView;
        return min > max ? (edgeA + edgeB) / 2 : Math.Clamp(centre, min, max);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (ppu <= 0) return;
        Point at = e.GetPosition(this);
        (double wx, double wy) = ToWorld(at);

        // From "whole island fills the window" down to about 0.4 m per pixel; never smaller than the window.
        ppu = Math.Clamp(ppu * (e.Delta > 0 ? 1.25 : 0.8), FitPpu, 1 / 40.0);

        // Keep the point under the pointer where it is.
        centreX = wx - (at.X - ActualWidth / 2) / (SignX * ppu);
        centreY = wy - (at.Y - ActualHeight / 2) / (SignY * ppu);
        ClampCentre();
        InvalidateVisual();
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            dragFrom = e.GetPosition(this);
            CaptureMouse();
        }
        else if (e.ChangedButton == MouseButton.Middle && player.HasFix)
        {
            centreX = player.PlayerX;
            centreY = player.PlayerY;
            ClampCentre();
            InvalidateVisual();
        }
        else if (e.ChangedButton == MouseButton.Right)
        {
            ToggleWaypoint(e.GetPosition(this));
        }
    }

    /// <summary>Right-click sets the navigation target (snapping to a marker); right-click on it clears it.</summary>
    private void ToggleWaypoint(Point at)
    {
        if (cfg.WaypointX is double wx && cfg.WaypointY is double wy && (ToScreen(wx, wy) - at).Length < 14)
        {
            nav.ClearTarget();
        }
        else if (markers.FindNear(ToScreen, at, HitRadius) is MapMarker m)
        {
            nav.SetTarget(m.X, m.Y);
        }
        else
        {
            (double x, double y) = ToWorld(at);
            nav.SetTarget(x, y);
        }
        InvalidateVisual();
    }

    // Badges appear once the map is zoomed in enough for them not to pile up.
    private bool Badges => ppu > FitPpu * 2.2;
    private double HitRadius => Badges ? 12 : 8;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        mouse = e.GetPosition(this);
        mouseInside = true;
        if (dragFrom is Point from && ppu > 0)
        {
            centreX -= (mouse.X - from.X) / (SignX * ppu);
            centreY -= (mouse.Y - from.Y) / (SignY * ppu);
            ClampCentre();
            dragFrom = mouse;
        }
        else
        {
            hovered = markers.FindNear(ToScreen, mouse, HitRadius);
        }
        InvalidateVisual();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        dragFrom = null;
        ReleaseMouseCapture();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        mouseInside = false;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        if (ppu <= 0) Fit();
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        dc.DrawRectangle(Backdrop, null, new Rect(0, 0, w, h));
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h)));

        layers.Draw(dc, ToScreen, w, h);
        MapView.DrawSectorGrid(dc, cfg, ToScreen, w, h, dip, labels: true, GridPen);

        // Dots for the whole-island view, pictogram badges once zoomed in.
        markers.Draw(dc, ToScreen, w, h, Badges, 1.1);

        if (cfg.WaypointX is double wx0 && cfg.WaypointY is double wy0)
        {
            Point target = ToScreen(wx0, wy0);
            if (player.HasFix)
            {
                Point me = ToScreen(player.PlayerX, player.PlayerY);
                // By road when driving; a straight dashed line on foot, or until the road route is ready.
                if (nav.Route is not null) nav.Draw(dc, ToScreen, me);
                else dc.DrawLine(MapView.RoutePen, me, target);
            }
            MapView.DrawWaypoint(dc, target, 8);
        }
        if (player.HasFix)
            MapView.DrawPlayer(dc, ToScreen(player.PlayerX, player.PlayerY), player.Heading, 1.4);
        dc.Pop();

        if (hovered is not null && mouseInside)
        {
            FormattedText label = MapView.Text(hovered.Label, 13, Brushes.White, dip);
            double lx = Math.Clamp(mouse.X, label.Width / 2 + 10, w - label.Width / 2 - 10);
            MapView.DrawPill(dc, label, lx, Math.Max(14, mouse.Y - 22));
        }

        if (player.HasFix)
        {
            string me = string.Create(CultureInfo.InvariantCulture,
                $"ВИ: {MapView.SectorCode(cfg, player.PlayerX, player.PlayerY)}  {player.PlayerX / 100:0} / {player.PlayerY / 100:0}");
            if (player.WaypointLabel is string label2) me += "   ·   ДО ТОЧКИ: " + label2;
            MapView.DrawPill(dc, MapView.Text(me, 13, Brushes.White, dip), w / 2, h - 46);
        }
        if (mouseInside)
        {
            (double wx, double wy) = ToWorld(mouse);
            string at = string.Create(CultureInfo.InvariantCulture,
                $"КУРСОР: {MapView.SectorCode(cfg, wx, wy)}  {wx / 100:0} / {wy / 100:0}");
            MapView.DrawPill(dc, MapView.Text(at, 13, Brushes.White, dip), w / 2, h - 20);
        }
    }
}
