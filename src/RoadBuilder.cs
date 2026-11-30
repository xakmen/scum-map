using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ScumMap;

/// <summary>
/// Developer tool: recognises roads and water in a level of map tiles by colour
/// and writes the terrain grid used for routing. Roads are drawn on the tiles as
/// clean lines: yellow for paved, pure white for dirt tracks.
/// </summary>
public static class RoadBuilder
{
    private const int TilePixels = 1280;

    /// <param name="tilesDir">A tile level folder, e.g. tiles/4.</param>
    /// <param name="perSide">Tiles per side in that folder.</param>
    /// <param name="shrink">How many source pixels make one grid cell along each axis.</param>
    public static RoadGrid Build(string tilesDir, int perSide, int shrink, Action<string> log)
    {
        int full = perSide * TilePixels;
        var mask = new byte[full * full];
        var buffer = new byte[TilePixels * TilePixels * 4];

        for (int ty = 0; ty < perSide; ty++)
        for (int tx = 0; tx < perSide; tx++)
        {
            BitmapSource tile = LoadBgra(Path.Combine(tilesDir, $"{tx}_{ty}.webp"));
            if (tile.PixelWidth != TilePixels || tile.PixelHeight != TilePixels)
                throw new InvalidDataException($"Tile {tx}_{ty} is not {TilePixels}px.");
            tile.CopyPixels(buffer, TilePixels * 4, 0);

            for (int y = 0; y < TilePixels; y++)
            {
                int row = (ty * TilePixels + y) * full + tx * TilePixels;
                for (int x = 0; x < TilePixels; x++)
                {
                    int i = (y * TilePixels + x) * 4;
                    mask[row + x] = Classify(buffer[i + 2], buffer[i + 1], buffer[i]);
                }
            }
        }
        log($"classified {full}x{full}: {Describe(mask)}");

        // Snow glints, surf and roofs can be pure white or yellow too, but only as specks.
        // The limits are for 5120 px across and grow with the area at finer levels.
        int areaScale = Math.Max(1, perSide * perSide / 16);
        RemoveSmall(mask, full, RoadGrid.Dirt, minPixels: 90 * areaScale);
        RemoveSmall(mask, full, RoadGrid.Paved, minPixels: 60 * areaScale);
        log($"after removing specks: {Describe(mask)}");

        int size = full / shrink;
        var cells = new byte[size * size];
        for (int cy = 0; cy < size; cy++)
        for (int cx = 0; cx < size; cx++)
        {
            int paved = 0, dirt = 0, water = 0;
            for (int dy = 0; dy < shrink; dy++)
            for (int dx = 0; dx < shrink; dx++)
            {
                switch (mask[(cy * shrink + dy) * full + cx * shrink + dx])
                {
                    case RoadGrid.Paved: paved++; break;
                    case RoadGrid.Dirt: dirt++; break;
                    case RoadGrid.Water: water++; break;
                }
            }
            // A road only has to touch the cell; water has to fill most of it.
            cells[cy * size + cx] =
                paved > 0 ? RoadGrid.Paved :
                dirt > 0 ? RoadGrid.Dirt :
                water * 4 >= shrink * shrink * 3 ? RoadGrid.Water : RoadGrid.Land;
        }
        log($"grid {size}x{size}: {Describe(cells)}");
        return new RoadGrid(size, cells);
    }

    private static byte Classify(byte r, byte g, byte b)
    {
        if (r > 205 && g > 150 && g < 225 && b < 95 && r - b > 130) return RoadGrid.Paved;
        // Dirt tracks are 1-2 px wide here, so their edges are blended down from pure white;
        // snow is greyer than this and anything else this bright is not neutral in colour.
        int min = Math.Min(r, Math.Min(g, b)), max = Math.Max(r, Math.Max(g, b));
        if (min > 212 && max - min < 16) return RoadGrid.Dirt;
        if (b > r + 20 && b >= g && r < 110) return RoadGrid.Water;
        return RoadGrid.Land;
    }

    /// <summary>Turns connected blobs of one class smaller than the limit back into land.</summary>
    private static void RemoveSmall(byte[] mask, int size, byte kind, int minPixels)
    {
        var seen = new bool[mask.Length];
        var stack = new Stack<int>();
        var blob = new List<int>();
        for (int start = 0; start < mask.Length; start++)
        {
            if (mask[start] != kind || seen[start]) continue;
            blob.Clear();
            stack.Push(start);
            seen[start] = true;
            while (stack.Count > 0)
            {
                int i = stack.Pop();
                blob.Add(i);
                int x = i % size, y = i / size;
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = x + dx, ny = y + dy;
                    if (nx < 0 || ny < 0 || nx >= size || ny >= size) continue;
                    int n = ny * size + nx;
                    if (mask[n] != kind || seen[n]) continue;
                    seen[n] = true;
                    stack.Push(n);
                }
            }
            if (blob.Count < minPixels)
                foreach (int i in blob) mask[i] = RoadGrid.Land;
        }
    }

    private static string Describe(byte[] cells)
    {
        var counts = new long[4];
        foreach (byte c in cells) counts[c]++;
        return $"land {counts[0]}, water {counts[1]}, dirt {counts[2]}, paved {counts[3]}";
    }

    private static BitmapSource LoadBgra(string path)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.UriSource = new Uri(path);
        bmp.EndInit();
        return new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
    }

    /// <summary>Saves the grid as a picture so the recognition can be checked by eye.</summary>
    public static void SavePreview(RoadGrid grid, string path, Int32Rect? region = null)
    {
        Int32Rect r = region ?? new Int32Rect(0, 0, grid.Size, grid.Size);
        var pixels = new byte[r.Width * r.Height * 4];
        for (int y = 0; y < r.Height; y++)
        for (int x = 0; x < r.Width; x++)
        {
            (byte red, byte green, byte blue) = grid.Cells[(r.Y + y) * grid.Size + r.X + x] switch
            {
                RoadGrid.Paved => ((byte)255, (byte)196, (byte)0),
                RoadGrid.Dirt => ((byte)255, (byte)255, (byte)255),
                RoadGrid.Water => ((byte)30, (byte)70, (byte)140),
                _ => ((byte)34, (byte)40, (byte)36),
            };
            int i = (y * r.Width + x) * 4;
            pixels[i] = blue; pixels[i + 1] = green; pixels[i + 2] = red; pixels[i + 3] = 255;
        }
        BitmapSource image = BitmapSource.Create(r.Width, r.Height, 96, 96, PixelFormats.Bgra32, null, pixels, r.Width * 4);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using FileStream fs = File.Create(path);
        png.Save(fs);
    }
}
