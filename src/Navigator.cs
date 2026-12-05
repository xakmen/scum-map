using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace ScumMap;

/// <summary>What a finished trip to the target came to.</summary>
public sealed record Trip(double Metres, double Seconds, double MovingSeconds, double MaxKmh)
{
    /// <summary>Average speed while actually moving; stops do not drag it down.</summary>
    public double AverageKmh => MovingSeconds > 1 ? Metres / MovingSeconds * 3.6 : 0;

    public string DistanceText => MapView.FormatDistance(Metres);
    public string TimeText => Navigator.FormatTime(Seconds);
    public string AverageText => string.Create(CultureInfo.InvariantCulture, $"{AverageKmh:0} км/год");
    public string MaxText => string.Create(CultureInfo.InvariantCulture, $"{MaxKmh:0} км/год");
}

/// <summary>
/// Keeps a route from the player to the navigation target: computes it in the
/// background, follows the player along it and recomputes when they stray.
/// </summary>
public sealed class Navigator
{
    internal const double OffRouteMetres = 60;

    private readonly Config cfg;
    private readonly RoadGrid? grid;
    private readonly DispatcherTimer timer;
    private CancellationTokenSource? running;
    private (double X, double Y)? routedTo;
    private DateTime lastStart = DateTime.MinValue;
    private int nearest; // index of the route point closest to the player

    private static readonly Pen RoutePen = MakePen(Color.FromRgb(0x2F, 0x80, 0xFF), 4);
    private static readonly Pen RouteEdge = MakePen(Color.FromArgb(0xC0, 0, 0, 0), 6);

    /// <summary>Supplies the player's position; null while it is unknown.</summary>
    public Func<(double X, double Y)?>? Player { get; set; }
    public Route? Route { get; private set; }
    public bool Calculating => running is not null;
    public bool HasRoads => grid is not null;
    /// <summary>Raised when the route appears, changes or is cleared.</summary>
    public event Action? Changed;

    public Navigator(Config cfg, RoadGrid? grid)
    {
        this.cfg = cfg;
        this.grid = grid;
        timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => { Measure(); CheckArrival(); Update(); };
        timer.Start();
    }

    /// <summary>On foot there is no road route: just a straight bearing to the target.</summary>
    public bool IsWalk => cfg.NavMode == "walk";
    public bool HasTarget => cfg.WaypointX is not null && cfg.WaypointY is not null;

    // ---- Arrival: reaching the target takes it off the map ----

    private const double ArriveMetres = 30, ArmMetres = 60, NoticeSeconds = 12;
    private double tripStartedAt = -1, tripMetres, tripMoving, tripMaxKmh;

    /// <summary>The trip that ended with the last arrival; forgotten when a new target is set.</summary>
    public Trip? LastTrip { get; private set; }
    private bool armed;
    private DateTime arrivedAt = DateTime.MinValue;

    /// <summary>True for a few seconds after the target was reached, for a "you have arrived" notice.</summary>
    public bool JustArrived => (DateTime.UtcNow - arrivedAt).TotalSeconds < NoticeSeconds;

    private void CheckArrival()
    {
        if (!cfg.ClearTargetOnArrival || StraightMetres is not double left) return;
        // Only a target that was further away than this counts: one set under one's feet stays put.
        if (left > ArmMetres) armed = true;
        if (!armed || left > ArriveMetres) return;

        arrivedAt = DateTime.UtcNow;
        double took = tripStartedAt < 0 ? 0 : clock.Elapsed.TotalSeconds - tripStartedAt;
        LastTrip = new Trip(tripMetres, took, tripMoving, tripMaxKmh);
        tripStartedAt = -1;
        ClearTarget();
        // One more redraw once the notice has had its time.
        var done = new DispatcherTimer { Interval = TimeSpan.FromSeconds(NoticeSeconds + 0.2) };
        done.Tick += (_, _) => { done.Stop(); Changed?.Invoke(); };
        done.Start();
    }

    public void SetTarget(double x, double y)
    {
        armed = false;
        arrivedAt = DateTime.MinValue;
        LastTrip = null;
        tripStartedAt = clock.Elapsed.TotalSeconds;
        tripMetres = tripMoving = tripMaxKmh = 0;
        cfg.WaypointX = x;
        cfg.WaypointY = y;
        cfg.Save();
        Update();
        Changed?.Invoke();
    }

    public void ClearTarget()
    {
        cfg.WaypointX = cfg.WaypointY = null;
        cfg.Save();
        Update();
        Changed?.Invoke();
    }

    public void SetMode(string mode)
    {
        cfg.NavMode = mode;
        cfg.Save();
        Update();
        Changed?.Invoke();
    }

    /// <summary>Straight-line distance from the player to the target, in metres.</summary>
    public double? StraightMetres
    {
        get
        {
            if (cfg.WaypointX is not double tx || cfg.WaypointY is not double ty) return null;
            if (Player?.Invoke() is not (double px, double py)) return null;
            return Math.Sqrt((tx - px) * (tx - px) + (ty - py) * (ty - py)) / 100;
        }
    }

    /// <summary>Call after the target is set or cleared, to react at once rather than on the next tick.</summary>
    public void Update()
    {
        if (IsWalk)
        {
            Clear();
            return;
        }
        if (grid is null) return;
        if (cfg.WaypointX is not double tx || cfg.WaypointY is not double ty || Player?.Invoke() is not (double px, double py))
        {
            if (cfg.WaypointX is null) Clear();
            return;
        }

        bool targetMoved = routedTo != (tx, ty);
        if (targetMoved) Clear();
        if (Route is not null)
        {
            nearest = NearestIndex(Route, px, py, nearest);
            (double nx, double ny) = Route.Points[nearest];
            double offBy = Math.Sqrt((nx - px) * (nx - px) + (ny - py) * (ny - py)) / 100;
            if (offBy < OffRouteMetres) return;
        }
        // Do not restart a search that is still running, nor more often than every few seconds.
        if (running is not null && !targetMoved) return;
        if (!targetMoved && (DateTime.UtcNow - lastStart).TotalSeconds < 3) return;
        _ = CalculateAsync(px, py, tx, ty);
    }

    private void Clear()
    {
        running?.Cancel();
        running = null;
        routedTo = null;
        if (Route is null) return;
        Route = null;
        Changed?.Invoke();
    }

    private async Task CalculateAsync(double px, double py, double tx, double ty)
    {
        running?.Cancel();
        var mine = new CancellationTokenSource();
        running = mine;
        routedTo = (tx, ty);
        lastStart = DateTime.UtcNow;
        Changed?.Invoke();

        double[] kmh = { cfg.SpeedOffRoadKmh, cfg.SpeedWaterKmh, cfg.SpeedDirtKmh, cfg.SpeedPavedKmh };
        Route? found = await Task.Run(() => Router.Find(grid!, cfg, px, py, tx, ty, kmh, mine.Token));

        if (running != mine) return; // superseded by a newer search or cleared
        running = null;
        Route = found;
        nearest = 0;
        Changed?.Invoke();
    }

    /// <summary>Searches around the previous position first, so following the route is cheap.</summary>
    internal static int NearestIndex(Route route, double px, double py, int hint)
    {
        int bestIndex = hint;
        double best = double.MaxValue;
        void Scan(int from, int to)
        {
            for (int i = Math.Max(0, from); i < Math.Min(route.Points.Length, to); i++)
            {
                (double x, double y) = route.Points[i];
                double d = (x - px) * (x - px) + (y - py) * (y - py);
                if (d < best) { best = d; bestIndex = i; }
            }
        }
        Scan(hint - 20, hint + 200);
        if (Math.Sqrt(best) / 100 > OffRouteMetres) Scan(0, route.Points.Length);
        return bestIndex;
    }

    public double? RemainingMetres => Route is null ? null : Route.TotalMetres - Route.MetresAt[nearest];

    // ---- The player's own pace: travel time comes from how fast they really move ----

    private const double DrivingFromKmh = 25, DefaultDriveKmh = 45;
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    private (double X, double Y)? lastPlace;
    private double lastAt, pace, stillFor = double.MaxValue, lastSavedAt;

    /// <summary>True while the player has moved within the last few seconds.</summary>
    public bool Moving => stillFor < 10 && pace > 0.6;

    /// <summary>
    /// The speed travel time is worked out from: the pace of the last seconds while moving,
    /// otherwise the usual pace measured earlier for the current mode.
    /// </summary>
    public double PaceKmh
    {
        get
        {
            if (Moving) return pace * 3.6;
            if (IsWalk) return cfg.LearnedWalkKmh > 0 ? cfg.LearnedWalkKmh : cfg.SpeedWalkKmh;
            return cfg.LearnedDriveKmh > 0 ? cfg.LearnedDriveKmh : DefaultDriveKmh;
        }
    }

    /// <summary>Once a second: how far the player got since the last look.</summary>
    private void Measure()
    {
        double now = clock.Elapsed.TotalSeconds;
        if (Player?.Invoke() is not (double x, double y))
        {
            lastPlace = null;
            return;
        }
        if (lastPlace is (double lx, double ly))
        {
            double dt = now - lastAt;
            if (dt < 0.5) return;
            double speed = Math.Sqrt((x - lx) * (x - lx) + (y - ly) * (y - ly)) / 100 / dt; // m/s
            if (dt > 5 || speed > 80)
            {
                // A gap in the tracking or a teleport says nothing about the pace.
            }
            else if (speed > 0.6)
            {
                stillFor = 0;
                pace = pace <= 0 ? speed : pace + (speed - pace) * (1 - Math.Exp(-dt / 12));
                Learn(speed * 3.6, dt, now);
                if (HasTarget)
                {
                    // A target that was already there when the program started: its trip begins now.
                    if (tripStartedAt < 0) { tripStartedAt = now - dt; tripMetres = tripMoving = tripMaxKmh = 0; }
                    tripMetres += speed * dt;
                    tripMoving += dt;
                    // The smoothed pace, so that one jittery second does not set a record.
                    tripMaxKmh = Math.Max(tripMaxKmh, pace * 3.6);
                }
            }
            else if (stillFor < double.MaxValue / 2) stillFor += dt;
        }
        lastPlace = (x, y);
        lastAt = now;
    }

    /// <summary>Folds a moment of movement into the usual pace, on foot or at the wheel by how fast it was.</summary>
    private void Learn(double kmh, double dt, double now)
    {
        double share = 1 - Math.Exp(-dt / 180);
        if (kmh >= DrivingFromKmh)
            cfg.LearnedDriveKmh = cfg.LearnedDriveKmh <= 0 ? kmh : cfg.LearnedDriveKmh + (kmh - cfg.LearnedDriveKmh) * share;
        else if (kmh >= 3)
            cfg.LearnedWalkKmh = cfg.LearnedWalkKmh <= 0 ? kmh : cfg.LearnedWalkKmh + (kmh - cfg.LearnedWalkKmh) * share;
        if (now - lastSavedAt < 120) return;
        lastSavedAt = now;
        cfg.Save();
    }

    /// <summary>Distance and time still to go, by road or straight depending on the mode; null without a target.</summary>
    public (double Metres, double Seconds)? Remaining
    {
        get
        {
            if (StraightMetres is not double straight) return null;
            double metres = !IsWalk && RemainingMetres is double byRoad ? byRoad : straight;
            return (metres, metres / (Math.Max(PaceKmh, 0.5) / 3.6));
        }
    }

    public static string FormatTime(double seconds) =>
        seconds < 90
            ? string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, seconds):0} с")
            : string.Create(CultureInfo.InvariantCulture, $"{seconds / 60:0} хв");

    /// <summary>"3.3 км · 5 хв", or null when there is no target.</summary>
    public string? Summary
    {
        get
        {
            if (Remaining is not (double metres, double seconds)) return null;
            string text = $"{MapView.FormatDistance(metres)} · {FormatTime(seconds)}";
            return !IsWalk && Route is null && Calculating ? text + " · рахую…" : text;
        }
    }

    /// <summary>Draws the part of the route still ahead of the player.</summary>
    public void Draw(DrawingContext dc, Func<double, double, Point> toScreen, Point playerOnScreen)
    {
        if (Route is null) return;
        var line = new StreamGeometry();
        using (StreamGeometryContext g = line.Open())
        {
            g.BeginFigure(playerOnScreen, isFilled: false, isClosed: false);
            Point last = playerOnScreen;
            for (int i = nearest + 1; i < Route.Points.Length; i++)
            {
                Point p = toScreen(Route.Points[i].X, Route.Points[i].Y);
                // Skip points that would land on the same pixel; always keep the final one.
                if (i < Route.Points.Length - 1 && Math.Abs(p.X - last.X) + Math.Abs(p.Y - last.Y) < 1.5) continue;
                g.LineTo(p, isStroked: true, isSmoothJoin: true);
                last = p;
            }
        }
        line.Freeze();
        dc.DrawGeometry(null, RouteEdge, line);
        dc.DrawGeometry(null, RoutePen, line);
    }

    private static Pen MakePen(Color color, double thickness)
    {
        var pen = new Pen(new SolidColorBrush(color), thickness)
        {
            LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round,
        };
        pen.Freeze();
        return pen;
    }
}
