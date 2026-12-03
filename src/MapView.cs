using System;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace ScumMap;

/// <summary>
/// The minimap: draws the map centred on the player, with motion smoothed
/// between samples. Also owns the player's position for the full-screen map.
/// </summary>
public sealed class MapView : FrameworkElement
{
    // SCUM's sector grid: the map square split 5 x 5. Columns 0..4 run east to west, rows Z,A,B,C,D south to north.
    public const string RowLetters = "ZABCD";

    private readonly Config cfg;
    private readonly MapLayers layers;
    private readonly Stopwatch clock = Stopwatch.StartNew();

    private double sampleX, sampleY;            // last sample
    private double velX, velY;                  // units per second
    private double sampleTime;                  // seconds on `clock`
    private double lastFrameTime;
    private bool animating;
    private TrackerStatus status = TrackerStatus.WaitingForGame;

    public static readonly Typeface Font =
        new(Ui.Font, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Condensed);
    private static readonly Brush Backdrop = Frozen(new SolidColorBrush(Color.FromRgb(0x1B, 0x1F, 0x22)));
    private static readonly Brush Shade = Frozen(new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)));
    private static readonly Pen GridPen = FrozenPen(Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF), 1);
    private static readonly Pen RimPen = FrozenPen(Color.FromArgb(0xE0, 0x10, 0x10, 0x10), 3);
    private static readonly Pen EditRimPen = FrozenPen(Color.FromRgb(0xFF, 0xC4, 0x00), 3);
    private static readonly Pen ArrowPen = FrozenPen(Colors.Black, 1.5);
    private static readonly Brush ArrowFill = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xC4, 0x00)));

    private readonly MarkerStore markers;

    /// <summary>The user's own markers; drawn on the minimap as well.</summary>
    public UserMarkers? Custom { get; set; }
    /// <summary>The friends in the group; drawn on the minimap as well.</summary>
    public Party? Party { get; set; }

    public MapView(Config cfg, MapLayers layers, MarkerStore markers)
    {
        this.cfg = cfg;
        this.layers = layers;
        this.markers = markers;
        layers.TileLoaded += InvalidateVisual;
        markers.Changed += InvalidateVisual;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
    }

    // ---- Player state, also read by the full-screen map ----
    public bool HasFix { get; private set; }
    /// <summary>Smoothed position, in world units.</summary>
    public double PlayerX { get; private set; }
    public double PlayerY { get; private set; }
    /// <summary>Degrees clockwise from map-up, or null while unknown.</summary>
    public double? Heading { get; private set; }
    /// <summary>Raised whenever the smoothed position or heading changes.</summary>
    public event Action? PlayerMoved;

    private bool editMode;
    /// <summary>Setup mode: the map takes the mouse, so say so on screen.</summary>
    public bool EditMode
    {
        get => editMode;
        set { editMode = value; InvalidateVisual(); }
    }

    public void SetStatus(TrackerStatus s)
    {
        status = s;
        InvalidateVisual();
    }

    public void Zoom(double factor)
    {
        cfg.ViewMeters = Math.Clamp(cfg.ViewMeters * factor, 150, 16000);
        InvalidateVisual();
    }

    public void AddSample(Location loc)
    {
        double now = clock.Elapsed.TotalSeconds;
        double dt = now - sampleTime;
        double dx = loc.X - sampleX, dy = loc.Y - sampleY;
        double dist = Math.Sqrt(dx * dx + dy * dy);

        // A jump this big is a teleport, respawn or the first fix: no smoothing across it.
        bool jump = !HasFix || dist > 20000 || dt > 3;
        if (jump || dt < 0.05)
        {
            velX = velY = 0;
            if (jump) { PlayerX = loc.X; PlayerY = loc.Y; snapTurn = true; }
        }
        else
        {
            velX = dx / dt;
            velY = dy / dt;
        }

        sampleX = loc.X; sampleY = loc.Y;
        sampleTime = now;
        HasFix = true;

        if (loc.Yaw is double yaw)
        {
            double rad = (yaw + cfg.YawOffset) * Math.PI / 180;
            Heading = ScreenAngle(Math.Cos(rad), Math.Sin(rad));
        }
        else if (Math.Sqrt(velX * velX + velY * velY) > 60) // moving: face the direction of travel
        {
            Heading = ScreenAngle(velX, velY);
        }

        if (snapTurn && Heading is double facing)
        {
            turn = facing;
            snapTurn = false;
        }
        StartAnimation();
        InvalidateVisual();
        PlayerMoved?.Invoke();
    }

    // The angle the rotating minimap is drawn at: it follows Heading smoothly instead of jumping at every sample.
    private double turn;
    private bool snapTurn = true;

    private double SignX => Math.Sign(cfg.WorldRightX - cfg.WorldLeftX);
    private double SignY => Math.Sign(cfg.WorldBottomY - cfg.WorldTopY);

    /// <summary>World direction to degrees clockwise from the top of the screen.</summary>
    private double ScreenAngle(double worldDx, double worldDy) =>
        Math.Atan2(worldDx * SignX, -(worldDy * SignY)) * 180 / Math.PI;

    private void StartAnimation()
    {
        if (animating) return;
        animating = true;
        lastFrameTime = clock.Elapsed.TotalSeconds;
        CompositionTarget.Rendering += OnFrame;
    }

    private void StopAnimation()
    {
        if (!animating) return;
        animating = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        double now = clock.Elapsed.TotalSeconds;
        double dt = now - lastFrameTime;
        if (dt < 0.03) return; // ~30 fps is plenty for a minimap
        lastFrameTime = now;

        // Predict a little past the last sample, but never further than about one interval.
        double ahead = Math.Min(now - sampleTime, cfg.IntervalMs / 1000.0 * 1.5);
        double targetX = sampleX + velX * ahead, targetY = sampleY + velY * ahead;

        double k = 1 - Math.Exp(-dt * 10);
        PlayerX += (targetX - PlayerX) * k;
        PlayerY += (targetY - PlayerY) * k;
        double turnLeft = 0;
        if (Heading is double facing)
        {
            turnLeft = ((facing - turn) % 360 + 540) % 360 - 180; // the short way round
            turn += turnLeft * k;
        }
        InvalidateVisual();
        PlayerMoved?.Invoke();

        bool settled = Math.Abs(targetX - PlayerX) < 5 && Math.Abs(targetY - PlayerY) < 5;
        bool predictionDone = now - sampleTime > cfg.IntervalMs / 1000.0 * 1.5;
        if (settled && Math.Abs(turnLeft) < 0.3 && (predictionDone || (velX == 0 && velY == 0))) StopAnimation();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double s = Math.Min(ActualWidth, ActualHeight);
        if (s <= 0) return;
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var bounds = new Rect(0, 0, s, s);
        Geometry clip = cfg.Round
            ? new EllipseGeometry(new Point(s / 2, s / 2), s / 2, s / 2)
            : new RectangleGeometry(bounds, 8, 8);

        dc.PushClip(clip);
        dc.DrawRectangle(Backdrop, null, bounds);

        double px = HasFix ? PlayerX : (cfg.WorldLeftX + cfg.WorldRightX) / 2;
        double py = HasFix ? PlayerY : (cfg.WorldTopY + cfg.WorldBottomY) / 2;
        // Before the first fix show the whole island.
        double viewUnits = HasFix ? cfg.ViewMeters * 100 : Math.Abs(cfg.WorldRightX - cfg.WorldLeftX) * 1.05;
        double ppu = s / viewUnits;

        // Turning with the view: the map is rotated about the player so that "ahead" is up.
        bool turning = cfg.RotateMinimap && HasFix && Heading is not null;
        double angle = turning ? -turn * Math.PI / 180 : 0, cos = Math.Cos(angle), sin = Math.Sin(angle);
        // A turned square shows more of the map in its corners, so the picture is drawn with a margin.
        double pad = turning ? s * 0.21 : 0;

        Point Flat(double wx, double wy) =>
            new(s / 2 + (wx - px) * SignX * ppu, s / 2 + (wy - py) * SignY * ppu);
        // Markers and the route are placed at turned positions but drawn upright.
        Point ToScreen(double wx, double wy)
        {
            Point p = Flat(wx, wy);
            double dx = p.X - s / 2, dy = p.Y - s / 2;
            return new Point(s / 2 + dx * cos - dy * sin, s / 2 + dx * sin + dy * cos);
        }
        Point Padded(double wx, double wy)
        {
            Point p = Flat(wx, wy);
            return new Point(p.X + pad, p.Y + pad);
        }

        if (turning)
        {
            dc.PushTransform(new RotateTransform(-turn, s / 2, s / 2));
            dc.PushTransform(new TranslateTransform(-pad, -pad));
        }
        layers.Draw(dc, Padded, s + pad * 2, s + pad * 2);
        DrawSectorGrid(dc, cfg, Padded, s + pad * 2, s + pad * 2, dip, labels: !layers.HasImagery, GridPen);
        if (turning)
        {
            dc.Pop();
            dc.Pop();
        }

        // Pictogram badges up close, plain dots once the view is wide enough for them to pile up.
        if (HasFix && cfg.MarkersOnMinimap)
        {
            double half = viewUnits / 2 * (turning ? 1.42 : 1);
            markers.Draw(dc, ToScreen, s, s, badges: cfg.ViewMeters <= 2500, 0.85,
                (px - half, py - half, px + half, py + half));
        }
        if (HasFix) Custom?.Draw(dc, ToScreen, s, s, 0.8);

        if (HasFix)
        {
            DrawWaypointOnMinimap(dc, ToScreen, s);
            Party?.Draw(dc, ToScreen, s, s, 0.85, dip, new Point(s / 2, s / 2), s / 2 - 12, turning ? turn : 0);
            DrawPlayer(dc, new Point(s / 2, s / 2), turning ? Heading - turn : Heading, 1);
        }
        if (turning)
        {
            // Where north went.
            FormattedText north = Text("N", 13, Ui.Accent, dip);
            double reach = s / 2 - 13;
            DrawPill(dc, north, s / 2 + Math.Sin(angle) * reach, s / 2 - Math.Cos(angle) * reach);
        }
        dc.Pop();

        Pen rim = editMode ? EditRimPen : RimPen;
        if (cfg.Round) dc.DrawEllipse(null, rim, new Point(s / 2, s / 2), s / 2 - 1.5, s / 2 - 1.5);
        else dc.DrawRoundedRectangle(null, rim, new Rect(1.5, 1.5, s - 3, s - 3), 8, 8);

        DrawLabels(dc, s, dip);
        if (editMode)
        {
            DrawPill(dc, Text("ПЕРЕМІЩЕННЯ", 14, Ui.Accent, dip), s / 2, s * 0.30);
            DrawPill(dc, Text("тягни · колесо: масштаб", 13, Brushes.White, dip), s / 2, s * 0.38);
            DrawPill(dc, Text("Ctrl+колесо: розмір", 13, Brushes.White, dip), s / 2, s * 0.45);
            DrawPill(dc, Text("Esc — готово", 13, Brushes.White, dip), s / 2, s * 0.52);
        }
    }

    // ---- Navigation target ----
    private static readonly Brush WaypointFill = Frozen(new SolidColorBrush(Color.FromRgb(0xE5, 0x39, 0x35)));
    private static readonly Pen WaypointRing = FrozenPen(Colors.White, 2);
    public static readonly Pen RoutePen = MakeRoutePen();

    private static Pen MakeRoutePen()
    {
        var pen = new Pen(new SolidColorBrush(Color.FromRgb(0xE5, 0x39, 0x35)), 2.5) { DashStyle = new DashStyle(new double[] { 3, 2 }, 0) };
        pen.Freeze();
        return pen;
    }

    public static void DrawWaypoint(DrawingContext dc, Point at, double radius) =>
        dc.DrawEllipse(WaypointFill, WaypointRing, at, radius, radius);

    /// <summary>Supplies the road route, when there is one.</summary>
    public Navigator? Nav { get; set; }

    /// <summary>"3.3 км · 5 хв" to the target, by road or straight depending on the mode.</summary>
    public string? WaypointLabel =>
        Nav?.Summary ?? (WaypointDistance is double straight ? FormatDistance(straight) : null);

    /// <summary>"B1K1": the sector plus its keypad-numbered ninth (7 8 9 across the top, 1 2 3 along the bottom).</summary>
    public static string SectorCode(Config cfg, double x, double y)
    {
        string sector = SectorName(cfg, x, y);
        if (sector == "--") return sector;
        double fx = (x - cfg.WorldRightX) / ((cfg.WorldLeftX - cfg.WorldRightX) / 5);
        double fy = (y - cfg.WorldBottomY) / ((cfg.WorldTopY - cfg.WorldBottomY) / 5);
        fx -= Math.Floor(fx);
        fy -= Math.Floor(fy);
        int column = 2 - Math.Min(2, (int)(fx * 3)); // x grows westwards, i.e. to the left on screen
        int row = Math.Min(2, (int)(fy * 3));        // y grows northwards, i.e. upwards
        return $"{sector}K{row * 3 + column + 1}";
    }

    /// <summary>Straight-line distance from the player to the navigation target, in metres.</summary>
    public double? WaypointDistance =>
        HasFix && cfg.WaypointX is double wx && cfg.WaypointY is double wy
            ? Math.Sqrt((wx - PlayerX) * (wx - PlayerX) + (wy - PlayerY) * (wy - PlayerY)) / 100
            : null;

    public static string FormatDistance(double metres) =>
        metres >= 1000
            ? string.Create(CultureInfo.InvariantCulture, $"{metres / 1000:0.00} км")
            : string.Create(CultureInfo.InvariantCulture, $"{metres:0} м");

    /// <summary>The target itself when it is in view; otherwise a pointer on the rim towards it.</summary>
    private void DrawWaypointOnMinimap(DrawingContext dc, Func<double, double, Point> toScreen, double s)
    {
        if (cfg.WaypointX is not double wx || cfg.WaypointY is not double wy) return;
        Point target = toScreen(wx, wy);
        var centre = new Point(s / 2, s / 2);
        Vector to = target - centre;
        double reach = s / 2 - 14;

        bool byRoad = Nav?.Route is not null;
        if (byRoad) Nav!.Draw(dc, toScreen, centre);

        if (to.Length <= reach)
        {
            if (!byRoad) dc.DrawLine(RoutePen, centre, target);
            DrawWaypoint(dc, target, 6);
            return;
        }

        to.Normalize();
        Point rim = centre + to * reach;
        if (!byRoad) dc.DrawLine(RoutePen, centre, rim);
        double angle = Math.Atan2(to.X, -to.Y) * 180 / Math.PI;
        var pointer = new StreamGeometry();
        using (StreamGeometryContext g = pointer.Open())
        {
            g.BeginFigure(new Point(0, -10), isFilled: true, isClosed: true);
            g.LineTo(new Point(7, 5), true, false);
            g.LineTo(new Point(-7, 5), true, false);
        }
        dc.PushTransform(new TranslateTransform(rim.X, rim.Y));
        dc.PushTransform(new RotateTransform(angle));
        dc.DrawGeometry(WaypointFill, WaypointRing, pointer);
        dc.Pop();
        dc.Pop();
    }

    /// <summary>Sector lines, and optionally the sector name in each cell's top-left corner.</summary>
    public static void DrawSectorGrid(DrawingContext dc, Config cfg, Func<double, double, Point> toScreen,
        double viewWidth, double viewHeight, double dip, bool labels, Pen pen)
    {
        // East and south edges of the map; columns count from the east, rows from the south.
        double east = cfg.WorldRightX, south = cfg.WorldBottomY;
        double stepX = (cfg.WorldLeftX - east) / 5, stepY = (cfg.WorldTopY - south) / 5;
        for (int i = 0; i <= 5; i++)
        {
            dc.DrawLine(pen, toScreen(east + i * stepX, south), toScreen(east + i * stepX, cfg.WorldTopY));
            dc.DrawLine(pen, toScreen(east, south + i * stepY), toScreen(cfg.WorldLeftX, south + i * stepY));
        }

        if (!labels) return;
        for (int col = 0; col < 5; col++)
        for (int row = 0; row < 5; row++)
        {
            // The cell's north-west corner, which is its top-left on screen.
            Point c = toScreen(east + (col + 1) * stepX, south + (row + 1) * stepY);
            if (c.X < -60 || c.Y < -30 || c.X > viewWidth || c.Y > viewHeight) continue;
            FormattedText t = Text($"{RowLetters[row]}{col}", 15, Brushes.White, dip);
            dc.DrawText(t, new Point(c.X + 6, c.Y + 4));
        }
    }

    /// <param name="fill">The arrow's colour; the player's own yellow when left out.</param>
    public static void DrawPlayer(DrawingContext dc, Point at, double? heading, double scale, Brush? fill = null)
    {
        fill ??= ArrowFill;
        if (heading is not double angle)
        {
            dc.DrawEllipse(fill, ArrowPen, at, 5 * scale, 5 * scale);
            return;
        }

        var arrow = new StreamGeometry();
        using (StreamGeometryContext g = arrow.Open())
        {
            g.BeginFigure(new Point(0, -11), isFilled: true, isClosed: true);
            g.LineTo(new Point(7, 8), true, false);
            g.LineTo(new Point(0, 4), true, false);
            g.LineTo(new Point(-7, 8), true, false);
        }
        dc.PushTransform(new TranslateTransform(at.X, at.Y));
        dc.PushTransform(new RotateTransform(angle));
        dc.PushTransform(new ScaleTransform(scale, scale));
        dc.DrawGeometry(fill, ArrowPen, arrow);
        dc.Pop();
        dc.Pop();
        dc.Pop();
    }

    private void DrawLabels(DrawingContext dc, double s, double dip)
    {
        string? top = status switch
        {
            TrackerStatus.WaitingForGame => HasFix ? null : "Чекаю на SCUM",
            TrackerStatus.PausedChat => "Чат відкрито — Esc",
            TrackerStatus.NoResponse => "Гра не відповідає на клавішу",
            _ => HasFix ? null : "Чекаю координати",
        };
        if (top is not null) DrawPill(dc, Text(top, 14, Brushes.White, dip), s / 2, s * 0.22);

        if (!HasFix) return;
        if (WaypointLabel is string toTarget)
            DrawPill(dc, Text(toTarget, 15, Ui.Accent, dip), s / 2, s * 0.13);
        else if (Nav?.JustArrived == true)
        {
            DrawPill(dc, Text("ВИ ПРИБУЛИ", 16, Ui.Good, dip), s / 2, s * 0.13);
            if (Nav.LastTrip is Trip trip && trip.Metres > 1)
            {
                DrawPill(dc, Text($"{trip.DistanceText} · {trip.TimeText}", 13, Brushes.White, dip), s / 2, s * 0.13 + 22);
                DrawPill(dc, Text($"середня {trip.AverageText}", 13, Brushes.White, dip), s / 2, s * 0.13 + 42);
            }
        }
        string bottom = string.Create(CultureInfo.InvariantCulture,
            $"{SectorCode(cfg, sampleX, sampleY)}  {sampleX / 100:0} / {sampleY / 100:0}");
        DrawPill(dc, Text(bottom, 14, Brushes.White, dip), s / 2, s * 0.85);
    }

    public static void DrawPill(DrawingContext dc, FormattedText t, double cx, double cy)
    {
        // Flat dark slabs, as in the game's own interface.
        var box = new Rect(cx - t.Width / 2 - 7, cy - t.Height / 2 - 2, t.Width + 14, t.Height + 4);
        dc.DrawRectangle(Shade, null, box);
        dc.DrawText(t, new Point(cx - t.Width / 2, cy - t.Height / 2));
    }

    public static string SectorName(Config cfg, double x, double y)
    {
        int col = (int)Math.Floor((x - cfg.WorldRightX) / ((cfg.WorldLeftX - cfg.WorldRightX) / 5));
        int row = (int)Math.Floor((y - cfg.WorldBottomY) / ((cfg.WorldTopY - cfg.WorldBottomY) / 5));
        if (col < 0 || col > 4 || row < 0 || row > 4) return "--";
        return $"{RowLetters[row]}{col}";
    }

    public static FormattedText Text(string s, double size, Brush brush, double dip) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Font, size, brush, dip);

    private static Brush Frozen(Brush b) { b.Freeze(); return b; }

    public static Pen FrozenPen(Color c, double thickness)
    {
        var pen = new Pen(new SolidColorBrush(c), thickness);
        pen.Freeze();
        return pen;
    }
}
