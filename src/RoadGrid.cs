using System;
using System.IO;
using System.IO.Compression;

namespace ScumMap;

/// <summary>
/// The island as a square grid of terrain cells, recognised from the map tiles.
/// Stored in data/roads.bin: "SRD1", the side length, then the cells, gzipped.
/// </summary>
public sealed class RoadGrid
{
    public const byte Land = 0, Water = 1, Dirt = 2, Paved = 3;

    public int Size { get; }
    public byte[] Cells { get; }

    public RoadGrid(int size, byte[] cells)
    {
        if (cells.Length != size * size) throw new ArgumentException("Cell count does not match the grid size.");
        Size = size;
        Cells = cells;
    }

    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, "data", "roads.bin");

    public static RoadGrid? TryLoad(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using FileStream fs = File.OpenRead(path);
            using var reader = new BinaryReader(fs);
            if (new string(reader.ReadChars(4)) != "SRD1") return null;
            int size = reader.ReadInt32();
            if (size < 16 || size > 8192) return null;

            var cells = new byte[size * size];
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            gz.ReadExactly(cells);
            return new RoadGrid(size, cells);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or EndOfStreamException)
        {
            return null; // no usable road data: navigation falls back to a straight line
        }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using FileStream fs = File.Create(path);
        using (var writer = new BinaryWriter(fs, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            writer.Write("SRD1".ToCharArray());
            writer.Write(Size);
        }
        using var gz = new GZipStream(fs, CompressionLevel.SmallestSize);
        gz.Write(Cells);
    }
}
