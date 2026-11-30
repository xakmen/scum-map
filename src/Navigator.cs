using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace ScumMap;

/// <summary>
/// Keeps a route from the player to the navigation target: computes it in the
/// background, follows the player along it and recomputes when they stray.
/// </summary>
public sealed class Navigator
{
    private const double OffRouteMetres = 60;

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
        timer.Tick += (_, _) => Update();
        timer.Start();
    }

    /// <summary>On foot there is no road route: just a straight bearing to the target.</summary>
    public bool IsWalk => cfg.NavMode == "walk";
    public bool HasTarget => cfg.WaypointX is not null && cfg.WaypointY is not null;

    public void SetTarget(double x, double y)
    {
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
    private static int NearestIndex(Route route, double px, double py, int hint)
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
    public double? RemainingSeconds => Route is null ? null : Route.TotalSeconds - Route.SecondsAt[nearest];

    /// <summary>Distance and time still to go, by road or straight depending on the mode; null without a target.</summary>
    public (double Metres, double Seconds)? Remaining
    {
        get
        {
            if (StraightMetres is not double straight) return null;
            if (!IsWalk && RemainingMetres is double metres && RemainingSeconds is double seconds) return (metres, seconds);
            double kmh = IsWalk ? cfg.SpeedWalkKmh : cfg.SpeedOffRoadKmh;
            return (straight, straight / (Math.Max(kmh, 0.1) / 3.6));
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
