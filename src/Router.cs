using System;
using System.Collections.Generic;
using System.Threading;

namespace ScumMap;

/// <summary>A computed route. Points are in world units; the cumulative arrays run alongside them.</summary>
public sealed class Route
{
    public required (double X, double Y)[] Points { get; init; }
    /// <summary>Metres travelled from the start to reach each point.</summary>
    public required double[] MetresAt { get; init; }
    /// <summary>Seconds from the start to reach each point.</summary>
    public required double[] SecondsAt { get; init; }
    /// <summary>Metres by terrain kind, indexed by the RoadGrid constants.</summary>
    public required double[] MetresByKind { get; init; }

    public double TotalMetres => MetresAt[^1];
    public double TotalSeconds => SecondsAt[^1];
}

/// <summary>
/// Fastest-path search over the terrain grid (A*). Every cell can be crossed, at
/// a speed that depends on what it is, so routes prefer roads but may leave them.
/// </summary>
public static class Router
{
    // Neighbour offsets and their length in cells.
    private static readonly (int Dx, int Dy, float Len)[] Steps =
    {
        (1, 0, 1), (-1, 0, 1), (0, 1, 1), (0, -1, 1),
        (1, 1, 1.4142135f), (1, -1, 1.4142135f), (-1, 1, 1.4142135f), (-1, -1, 1.4142135f),
    };

    /// <param name="kmh">Speed on each terrain kind, indexed by the RoadGrid constants.</param>
    public static Route? Find(RoadGrid grid, Config cfg, double fromX, double fromY, double toX, double toY,
        double[] kmh, CancellationToken cancel)
    {
        int n = grid.Size;
        double unitsPerCellX = (cfg.WorldRightX - cfg.WorldLeftX) / n, unitsPerCellY = (cfg.WorldBottomY - cfg.WorldTopY) / n;
        float cellMetres = (float)(Math.Abs(unitsPerCellX) / 100);

        int Cell(double world, double origin, double perCell) =>
            Math.Clamp((int)Math.Floor((world - origin) / perCell), 0, n - 1);
        int sx = Cell(fromX, cfg.WorldLeftX, unitsPerCellX), sy = Cell(fromY, cfg.WorldTopY, unitsPerCellY);
        int gx = Cell(toX, cfg.WorldLeftX, unitsPerCellX), gy = Cell(toY, cfg.WorldTopY, unitsPerCellY);
        int start = sy * n + sx, goal = gy * n + gx;

        // Seconds to cross one cell-length of each kind.
        var secondsPerCell = new float[4];
        float fastest = float.MaxValue;
        for (int k = 0; k < 4; k++)
        {
            secondsPerCell[k] = cellMetres / (float)(Math.Max(kmh[k], 0.1) / 3.6);
            fastest = Math.Min(fastest, secondsPerCell[k]);
        }

        byte[] cells = grid.Cells;
        var best = new float[cells.Length];
        Array.Fill(best, float.PositiveInfinity);
        var cameFrom = new byte[cells.Length]; // index into Steps, +1; 0 = none
        var closed = new bool[cells.Length];
        var open = new PriorityQueue<int, float>();

        float Heuristic(int x, int y)
        {
            int dx = Math.Abs(x - gx), dy = Math.Abs(y - gy);
            return (Math.Max(dx, dy) + 0.4142135f * Math.Min(dx, dy)) * fastest;
        }

        best[start] = 0;
        open.Enqueue(start, Heuristic(sx, sy));
        int popped = 0;
        while (open.TryDequeue(out int current, out _))
        {
            if (closed[current]) continue;
            closed[current] = true;
            if (current == goal) break;
            if ((++popped & 0xFFF) == 0 && cancel.IsCancellationRequested) return null;

            int cx = current % n, cy = current / n;
            float here = secondsPerCell[cells[current]];
            for (int s = 0; s < Steps.Length; s++)
            {
                int nx = cx + Steps[s].Dx, ny = cy + Steps[s].Dy;
                if (nx < 0 || ny < 0 || nx >= n || ny >= n) continue;
                int next = ny * n + nx;
                if (closed[next]) continue;
                // Half the step is on this cell's surface, half on the next one's.
                float cost = best[current] + Steps[s].Len * (here + secondsPerCell[cells[next]]) / 2;
                if (cost >= best[next]) continue;
                best[next] = cost;
                cameFrom[next] = (byte)(s + 1);
                open.Enqueue(next, cost + Heuristic(nx, ny));
            }
        }
        if (!closed[goal]) return null;

        // Walk back from the goal, then turn the cells into world points.
        var path = new List<int>();
        for (int c = goal; ; )
        {
            path.Add(c);
            if (c == start) break;
            (int dx, int dy, _) = Steps[cameFrom[c] - 1];
            c -= dy * n + dx;
        }
        path.Reverse();

        var points = new (double X, double Y)[path.Count];
        var metresAt = new double[path.Count];
        var secondsAt = new double[path.Count];
        var byKind = new double[4];
        for (int i = 0; i < path.Count; i++)
        {
            int c = path[i];
            points[i] = (cfg.WorldLeftX + (c % n + 0.5) * unitsPerCellX, cfg.WorldTopY + (c / n + 0.5) * unitsPerCellY);
            if (i == 0) continue;
            int p = path[i - 1];
            double len = (c % n != p % n && c / n != p / n ? 1.4142135 : 1) * cellMetres;
            metresAt[i] = metresAt[i - 1] + len;
            secondsAt[i] = best[c];
            byKind[cells[c]] += len;
        }
        // Put the real start and end on the ends rather than their cell centres.
        points[0] = (fromX, fromY);
        points[^1] = (toX, toY);

        return new Route { Points = points, MetresAt = metresAt, SecondsAt = secondsAt, MetresByKind = byKind };
    }
}
