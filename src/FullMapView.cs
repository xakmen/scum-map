using System;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ScumMap;

/// <summary>
/// The full map: drag to pan, wheel to zoom, right-click for the menu (route here, own markers),
/// middle-click to centre on the player.
///
/// It is drawn as two layers. The map layer (tiles, grid, markers, route) is only redrawn
/// when the view or the data changes; the overlay (hover label, coordinate read-outs)
/// is redrawn on every mouse move, which therefore costs almost nothing.
/// </summary>
public sealed class FullMapView : FrameworkElement
{
    private readonly Config cfg;
    private readonly MapLayers layers;
    private readonly MapView player;
    private readonly MarkerStore markers;
    private readonly UserMarkers custom;
    private readonly Navigator nav;
    private readonly Party party;
    private readonly DrawingVisual mapLayer = new(), overlay = new();

    private double centreX, centreY; // world point at the middle of the view
    private double ppu;              // screen pixels per world unit
    private Point? dragFrom;
    private Point mouse;
    private bool mouseInside;
    private MapMarker? hovered;
    private UserMarker? hoveredOwn;
    private bool seeThrough, wasAtFit = true;

    /// <summary>Right-click on the map: where, the world point to act on (snapped to a marker), and the user's marker there.</summary>
    public event Action<Point, double, double, UserMarker?>? MenuRequested;
    /// <summary>Any mouse press or wheel turn on the map.</summary>
    public event Action? Pressed;
    /// <summary>The view reached or left the whole-island zoom.</summary>
    public event Action? FitChanged;

    /// <summary>True while the whole island exactly fills the view.</summary>
    public bool AtFit => ppu <= FitPpu * 1.0001;

    /// <summary>
    /// Leaves out the map picture, so that in a see-through window the game's own map shows
    /// with only the markers, the route and the player drawn over it.
    /// </summary>
    public bool SeeThrough
    {
        get => seeThrough;
        set { seeThrough = value; RequestMap(); }
    }
    private bool mapDirty, overlayDirty, renderQueued;

    private static readonly Brush Backdrop = Ui.Make(0xFF, 0x10, 0x13, 0x15);
    private static readonly Brush Film = Ui.Make(0x01, 0, 0, 0);
    private static readonly Pen GridPen = MapView.FrozenPen(Color.FromArgb(0x90, 0, 0, 0), 1.5);

    public FullMapView(Config cfg, MapLayers layers, MapView player, MarkerStore markers, UserMarkers custom, Navigator nav, Party party)
    {
        this.party = party;
        this.cfg = cfg;
        this.layers = layers;
        this.player = player;
        this.markers = markers;
        this.custom = custom;
        this.nav = nav;
        Focusable = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
        AddVisualChild(mapLayer);
        AddVisualChild(overlay);

        layers.TileLoaded += RequestMap;
        markers.Changed += RequestMap;
        custom.Changed += RequestMap;
        nav.Changed += RequestMap;
        player.PlayerMoved += RequestMap;
        party.Moved += RequestMap;
        IsVisibleChanged += (_, _) => RequestMap();
    }

    protected override int VisualChildrenCount => 2;
    protected override Visual GetVisualChild(int index) => index == 0 ? mapLayer : overlay;
    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        // A fitted view stays fitted to the new size; a zoomed one keeps its zoom as far as it still covers the window.
        if (ppu > 0)
        {
            if (wasAtFit) FitView();
            else
            {
                ppu = Math.Max(ppu, FitPpu);
                ClampCentre();
            }
        }
        RequestMap();
    }

    // ---- Redraw scheduling: any number of requests within a frame become one redraw ----

    private void RequestMap()
    {
        if (AtFit != wasAtFit)
        {
            wasAtFit = AtFit;
            FitChanged?.Invoke();
        }
        mapDirty = overlayDirty = true;
        Queue();
    }

    private void RequestOverlay()
    {
        overlayDirty = true;
        Queue();
    }

    private void Queue()
    {
        if (renderQueued || !IsVisible) return;
        renderQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, RenderNow);
    }

    /// <summary>Redraws whatever is out of date right away. Also used for off-screen snapshots.</summary>
    public void RenderNow()
    {
        renderQueued = false;
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        if (ppu <= 0) FitView();
        if (mapDirty) DrawMap();
        if (overlayDirty) DrawOverlay();
        mapDirty = overlayDirty = false;
    }

    /// <summary>For snapshots: marks everything stale regardless of visibility and redraws.</summary>
    public void ForceRender()
    {
        mapDirty = overlayDirty = true;
        RenderNow();
    }

    // ---- View ----

    private double MapUnits => Math.Abs(cfg.WorldRightX - cfg.WorldLeftX);
    private double SignX => Math.Sign(cfg.WorldRightX - cfg.WorldLeftX);
    private double SignY => Math.Sign(cfg.WorldBottomY - cfg.WorldTopY);
    // The scale at which the map exactly covers the window (its longer side, if it is not square).
    private double FitPpu => Math.Max(ActualWidth, ActualHeight) / MapUnits;
    // Badges appear once the map is zoomed in enough for them not to pile up.
    private bool Badges => ppu > FitPpu * 2.2;
    private double HitRadius => Badges ? 12 : 8;

    private void FitView()
    {
        ppu = FitPpu;
        centreX = (cfg.WorldLeftX + cfg.WorldRightX) / 2;
        centreY = (cfg.WorldTopY + cfg.WorldBottomY) / 2;
    }

    /// <summary>Shows the whole island, as the game's own map does when it opens.</summary>
    public void Fit()
    {
        FitView();
        RequestMap();
    }

    /// <summary>After the window changed size: keeps the zoom and the place, as far as they still fit.</summary>
    public void KeepView()
    {
        if (ppu <= 0 || ActualWidth <= 0) { Fit(); return; }
        ppu = Math.Clamp(ppu, FitPpu, 1 / 40.0);
        ClampCentre();
        RequestMap();
    }

    /// <summary>Centres on the player and magnifies the fitted view by the given factor.</summary>
    public void ZoomAtPlayer(double factor)
    {
        ppu = Math.Clamp(FitPpu * factor, FitPpu, 1 / 40.0);
        if (player.HasFix) { centreX = player.PlayerX; centreY = player.PlayerY; }
        ClampCentre();
        RequestMap();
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

    // ---- Mouse ----

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (ppu <= 0) return;
        Pressed?.Invoke();
        Point at = e.GetPosition(this);
        (double wx, double wy) = ToWorld(at);

        // From "whole island fills the window" down to about 0.4 m per pixel; never smaller than the window.
        ppu = Math.Clamp(ppu * (e.Delta > 0 ? 1.25 : 0.8), FitPpu, 1 / 40.0);

        // Keep the point under the pointer where it is.
        centreX = wx - (at.X - ActualWidth / 2) / (SignX * ppu);
        centreY = wy - (at.Y - ActualHeight / 2) / (SignY * ppu);
        ClampCentre();
        RequestMap();
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        Pressed?.Invoke();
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
            RequestMap();
        }
        else if (e.ChangedButton == MouseButton.Right)
        {
            OpenMenu(e.GetPosition(this));
        }
    }

    /// <summary>Right-click on the target clears it; anywhere else it asks for the menu (route here, own markers).</summary>
    private void OpenMenu(Point at)
    {
        (double x, double y) = ToWorld(at);
        if (cfg.WaypointX is double wx && cfg.WaypointY is double wy && (ToScreen(wx, wy) - at).Length < 14)
        {
            nav.ClearTarget();
            return;
        }
        UserMarker? own = custom.FindNear(x, y, OwnHitRadius / ppu);
        if (own is not null) (x, y) = (own.X, own.Y);
        else if (markers.FindNear(x, y, HitRadius / ppu) is MapMarker m) (x, y) = (m.X, m.Y);
        MenuRequested?.Invoke(at, x, y, own);
    }

    private const double OwnHitRadius = 14;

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
            hovered = null;
            hoveredOwn = null;
            RequestMap();
            return;
        }
        if (ppu > 0)
        {
            (double x, double y) = ToWorld(mouse);
            hoveredOwn = custom.FindNear(x, y, OwnHitRadius / ppu);
            hovered = hoveredOwn is null ? markers.FindNear(x, y, HitRadius / ppu) : null;
        }
        RequestOverlay(); // the map itself has not changed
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
        hovered = null;
        hoveredOwn = null;
        RequestOverlay();
    }

    // ---- Drawing ----

    private void DrawMap()
    {
        double w = ActualWidth, h = ActualHeight;
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        using DrawingContext dc = mapLayer.RenderOpen();

        // See-through: a barely-there film instead of the picture, so the window still takes the mouse.
        dc.DrawRectangle(seeThrough ? Film : Backdrop, null, new Rect(0, 0, w, h));
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h)));

        if (!seeThrough)
        {
            layers.Draw(dc, ToScreen, w, h);
            MapView.DrawSectorGrid(dc, cfg, ToScreen, w, h, dip, labels: true, GridPen);
        }

        // Dots for the whole-island view, pictogram badges once zoomed in.
        (double x0, double y0) = ToWorld(new Point(-20, -20));
        (double x1, double y1) = ToWorld(new Point(w + 20, h + 20));
        markers.Draw(dc, ToScreen, w, h, Badges, 1.1, (x0, y0, x1, y1));
        custom.Draw(dc, ToScreen, w, h, 1);

        if (cfg.WaypointX is double wx && cfg.WaypointY is double wy)
        {
            Point target = ToScreen(wx, wy);
            if (player.HasFix)
            {
                Point me = ToScreen(player.PlayerX, player.PlayerY);
                // By road when driving; a straight dashed line on foot, or until the road route is ready.
                if (nav.Route is not null) nav.Draw(dc, ToScreen, me);
                else dc.DrawLine(MapView.RoutePen, me, target);
            }
            MapView.DrawWaypoint(dc, target, 8);
        }
        party.Draw(dc, ToScreen, w, h, 1.2, dip);
        if (player.HasFix)
            MapView.DrawPlayer(dc, ToScreen(player.PlayerX, player.PlayerY), player.Heading, 1.4);
        dc.Pop();

        if (player.HasFix)
        {
            string me = string.Create(CultureInfo.InvariantCulture,
                $"ВИ: {MapView.SectorCode(cfg, player.PlayerX, player.PlayerY)}  {player.PlayerX / 100:0} / {player.PlayerY / 100:0}");
            if (player.WaypointLabel is string toTarget) me += "   ·   ДО ТОЧКИ: " + toTarget;
            MapView.DrawPill(dc, MapView.Text(me, 13, Brushes.White, dip), w / 2, h - 46);
        }
        if (nav.JustArrived) DrawArrival(dc, w, h, dip);
    }

    /// <summary>For a few seconds after reaching the target: a card with what the trip came to.</summary>
    private void DrawArrival(DrawingContext dc, double w, double h, double dip)
    {
        FormattedText title = MapView.Text("ВИ ПРИБУЛИ", 30, Ui.Good, dip);
        var lines = new System.Collections.Generic.List<FormattedText>();
        if (nav.LastTrip is Trip trip && trip.Metres > 1)
        {
            lines.Add(MapView.Text($"ШЛЯХ  {trip.DistanceText}     ЧАС  {trip.TimeText}", 16, Brushes.White, dip));
            lines.Add(MapView.Text($"СЕРЕДНЯ  {trip.AverageText}     МАКС.  {trip.MaxText}", 16, Brushes.White, dip));
        }
        double width = title.Width, height = title.Height + 6;
        foreach (FormattedText line in lines)
        {
            width = Math.Max(width, line.Width);
            height += line.Height + 4;
        }
        var box = new Rect(w / 2 - width / 2 - 22, h * 0.14, width + 44, height + 22);
        dc.DrawRectangle(ArrivalShade, ArrivalEdge, box);
        dc.DrawRectangle(Ui.Good, null, new Rect(box.X, box.Y, box.Width, 4));
        double y = box.Y + 12;
        dc.DrawText(title, new Point(w / 2 - title.Width / 2, y));
        y += title.Height + 6;
        foreach (FormattedText line in lines)
        {
            dc.DrawText(line, new Point(w / 2 - line.Width / 2, y));
            y += line.Height + 4;
        }
    }

    private static readonly Brush ArrivalShade = Ui.Make(0xEE, 0x12, 0x13, 0x14);
    private static readonly Pen ArrivalEdge = MapView.FrozenPen(Color.FromRgb(0x4A, 0x4C, 0x50), 1);

    private void DrawOverlay()
    {
        double w = ActualWidth, h = ActualHeight;
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        using DrawingContext dc = overlay.RenderOpen();
        if (!mouseInside || ppu <= 0) return;

        string? name = hoveredOwn is not null ? UserMarkers.Label(hoveredOwn) : hovered?.Label;
        if (name is not null)
        {
            FormattedText label = MapView.Text(name, 14, Brushes.White, dip);
            double x = Math.Clamp(mouse.X, label.Width / 2 + 10, w - label.Width / 2 - 10);
            MapView.DrawPill(dc, label, x, Math.Max(14, mouse.Y - 24));
        }

        (double wx, double wy) = ToWorld(mouse);
        string at = string.Create(CultureInfo.InvariantCulture,
            $"КУРСОР: {MapView.SectorCode(cfg, wx, wy)}  {wx / 100:0} / {wy / 100:0}");
        MapView.DrawPill(dc, MapView.Text(at, 13, Brushes.White, dip), w / 2, h - 20);
    }
}
