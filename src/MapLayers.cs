using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ScumMap;

/// <summary>
/// The map imagery shared by the minimap and the full-screen map: a small
/// overview picture plus folders of tiles at increasing detail. Tile folders
/// are named by the number of tiles per side (tiles/2, tiles/4, tiles/8).
/// </summary>
public sealed class MapLayers
{
    private const double TilePixels = 1280;

    private readonly Config cfg;
    private readonly BitmapSource? overview;
    private readonly List<TileCache> levels = new(); // coarse to fine

    /// <summary>Raised on the UI thread when a tile finishes loading.</summary>
    public event Action? TileLoaded;

    public bool HasImagery => overview is not null || levels.Count > 0;

    public MapLayers(Config cfg, Dispatcher dispatcher)
    {
        this.cfg = cfg;
        overview = LoadOverview(cfg.ResolveMapPath());

        string dir = cfg.ResolveTilesDir();
        if (!Directory.Exists(dir)) return;
        foreach (string sub in Directory.GetDirectories(dir))
        {
            if (!int.TryParse(Path.GetFileName(sub), out int perSide) || perSide < 1) continue;
            var cache = new TileCache(sub, perSide, dispatcher, () => TileLoaded?.Invoke());
            if (cache.Available) levels.Add(cache);
        }
        levels.Sort((a, b) => a.PerSide.CompareTo(b.PerSide));
    }

    private static BitmapSource? LoadOverview(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception) { return null; } // unreadable image: the tiles or the plain grid still work
    }

    /// <summary>Draws the map into a viewport of the given size.</summary>
    public void Draw(DrawingContext dc, Func<double, double, Point> toScreen, double viewWidth, double viewHeight)
    {
        Point topLeft = toScreen(cfg.WorldLeftX, cfg.WorldTopY);
        Point bottomRight = toScreen(cfg.WorldRightX, cfg.WorldBottomY);
        double mapOnScreen = Math.Abs(bottomRight.X - topLeft.X);

        if (overview is not null) dc.DrawImage(overview, new Rect(topLeft, bottomRight));
        if (levels.Count == 0) return;
        // Shown this small, the overview picture is already as sharp as the screen.
        if (overview is not null && mapOnScreen <= overview.PixelWidth * 1.1) return;

        // The coarsest level that is not being stretched; otherwise the finest there is.
        TileCache level = levels.FirstOrDefault(l => mapOnScreen / l.PerSide <= TilePixels * 1.1) ?? levels[^1];

        int n = level.PerSide;
        double spanX = (cfg.WorldRightX - cfg.WorldLeftX) / n, spanY = (cfg.WorldBottomY - cfg.WorldTopY) / n;
        for (int x = 0; x < n; x++)
        for (int y = 0; y < n; y++)
        {
            var rect = new Rect(
                toScreen(cfg.WorldLeftX + x * spanX, cfg.WorldTopY + y * spanY),
                toScreen(cfg.WorldLeftX + (x + 1) * spanX, cfg.WorldTopY + (y + 1) * spanY));
            if (rect.Right < 0 || rect.Bottom < 0 || rect.Left > viewWidth || rect.Top > viewHeight) continue;

            BitmapSource? tile = level.Get(x, y);
            if (tile is null) continue; // still loading: the overview shows through
            rect.Inflate(0.5, 0.5);     // hide hairline seams between neighbouring tiles
            dc.DrawImage(tile, rect);
        }
    }
}
