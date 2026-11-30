using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ScumMap;

/// <summary>
/// Loads detailed map tiles from disk on demand, off the UI thread, and keeps
/// only the most recently used ones in memory.
/// </summary>
public sealed class TileCache
{
    private const int MaxTiles = 16; // about 6.5 MB each once decoded

    private readonly string dir;
    private readonly Dispatcher dispatcher;
    private readonly Action onTileLoaded;
    private readonly Dictionary<(int, int), BitmapSource?> tiles = new();
    private readonly LinkedList<(int, int)> recent = new();
    private readonly HashSet<(int, int)> loading = new();

    public int PerSide { get; }
    public bool Available { get; }

    public TileCache(string dir, int perSide, Dispatcher dispatcher, Action onTileLoaded)
    {
        this.dir = dir;
        this.dispatcher = dispatcher;
        this.onTileLoaded = onTileLoaded;
        PerSide = Math.Max(1, perSide);
        Available = Directory.Exists(dir) && File.Exists(PathOf(0, 0));
    }

    private string PathOf(int x, int y) => Path.Combine(dir, $"{x}_{y}.webp");

    /// <summary>Returns the tile if it is in memory; otherwise starts loading it and returns null.</summary>
    public BitmapSource? Get(int x, int y)
    {
        var key = (x, y);
        if (tiles.TryGetValue(key, out BitmapSource? tile))
        {
            recent.Remove(key);
            recent.AddFirst(key);
            return tile;
        }
        if (loading.Add(key)) _ = LoadAsync(key);
        return null;
    }

    private async Task LoadAsync((int X, int Y) key)
    {
        string path = PathOf(key.X, key.Y);
        BitmapSource? bitmap = await Task.Run(() =>
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(path);
                bmp.EndInit();
                bmp.Freeze();
                return (BitmapSource?)bmp;
            }
            catch (Exception) { return null; } // missing or unreadable tile: the overview shows through
        });

        await dispatcher.InvokeAsync(() =>
        {
            loading.Remove(key);
            tiles[key] = bitmap; // a failed tile is remembered as null so it is not retried every frame
            recent.AddFirst(key);
            while (recent.Count > MaxTiles)
            {
                tiles.Remove(recent.Last!.Value);
                recent.RemoveLast();
            }
            if (bitmap is not null) onTileLoaded();
        });
    }
}
