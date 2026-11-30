using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;

namespace ScumMap;

public sealed class MarkerCategory
{
    public int Id { get; init; }
    /// <summary>The original English name; pictograms and defaults are keyed by it.</summary>
    public string Key { get; init; } = "";
    public string SectionKey { get; init; } = "";
    /// <summary>The name shown to the user.</summary>
    public string Name { get; init; } = "";
    public string Section { get; init; } = "";
    public Brush Fill { get; init; } = Brushes.Gray;
    public Brush Ink { get; init; } = Brushes.White;
    public Pen Ring { get; init; } = new(Brushes.White, 1);
    public bool Enabled { get; set; }
    public int Count { get; set; }
    /// <summary>
    /// The category's round pictogram badge and its small dot, as ready-made pictures.
    /// Drawing thousands of pictures is far cheaper than re-tessellating glyph outlines every frame.
    /// </summary>
    public ImageSource? Badge { get; set; }
    public ImageSource? Dot { get; set; }
}

public sealed class MapMarker
{
    public MarkerCategory Category { get; init; } = null!;
    public double X { get; init; }
    public double Y { get; init; }
    public double Z { get; init; }
    public string? Title { get; init; }
    public string Label => Title is null ? Category.Name : $"{Title} ({Category.Name})";
}

/// <summary>Points of interest loaded from data/markers.json, and which categories are switched on.</summary>
public sealed class MarkerStore
{
    public const string OtherSection = "Other";

    // Switched off until asked for: they are numerous enough to bury everything else.
    private static readonly string[] SectionsOffByDefault = { "Crops", "Vehicles", "Construction materials" };

    private readonly Config cfg;
    private readonly List<MapMarker> markers = new();

    public IReadOnlyList<MarkerCategory> Categories { get; }
    public int Count => markers.Count;

    /// <summary>Raised when categories are switched on or off.</summary>
    public event Action? Changed;

    public MarkerStore(Config cfg)
    {
        this.cfg = cfg;
        var categories = new Dictionary<int, MarkerCategory>();
        string path = Path.Combine(AppContext.BaseDirectory, "data", "markers.json");
        try
        {
            if (File.Exists(path)) Load(path, categories);
        }
        catch (Exception e) when (e is JsonException or IOException or KeyNotFoundException or InvalidOperationException)
        {
            // A damaged data file costs the markers, not the map.
            categories.Clear();
            markers.Clear();
        }
        var ukrainian = StringComparer.Create(new System.Globalization.CultureInfo("uk-UA"), ignoreCase: true);
        Categories = categories.Values
            .OrderBy(c => c.SectionKey == OtherSection ? 1 : 0) // the catch-all section goes last
            .ThenBy(c => c.Section, ukrainian)
            .ThenBy(c => c.Name, ukrainian)
            .ToList();

        HashSet<int>? saved = cfg.EnabledCategories is null ? null : new HashSet<int>(cfg.EnabledCategories);
        foreach (MarkerCategory c in Categories)
        {
            c.Enabled = saved is null ? !SectionsOffByDefault.Contains(c.SectionKey) : saved.Contains(c.Id);
            (c.Badge, c.Dot) = MarkerIcons.BuildPictures(c);
        }
        BuildGrid();
    }

    // ---- Spatial index: the map cut into GridSide x GridSide buckets ----
    private const int GridSide = 48;
    private readonly List<MapMarker>[] buckets = new List<MapMarker>[GridSide * GridSide];
    private double gridMinX, gridMinY, gridStepX, gridStepY;

    private void BuildGrid()
    {
        gridMinX = Math.Min(cfg.WorldLeftX, cfg.WorldRightX);
        gridMinY = Math.Min(cfg.WorldTopY, cfg.WorldBottomY);
        gridStepX = Math.Abs(cfg.WorldLeftX - cfg.WorldRightX) / GridSide;
        gridStepY = Math.Abs(cfg.WorldTopY - cfg.WorldBottomY) / GridSide;
        for (int i = 0; i < buckets.Length; i++) buckets[i] = new List<MapMarker>();
        foreach (MapMarker m in markers) buckets[CellY(m.Y) * GridSide + CellX(m.X)].Add(m);
    }

    private int CellX(double x) => Math.Clamp((int)((x - gridMinX) / gridStepX), 0, GridSide - 1);
    private int CellY(double y) => Math.Clamp((int)((y - gridMinY) / gridStepY), 0, GridSide - 1);

    /// <summary>The enabled markers in the buckets touching a world rectangle (a superset of those inside it).</summary>
    private IEnumerable<MapMarker> InRect(double x0, double y0, double x1, double y1)
    {
        int cx0 = CellX(Math.Min(x0, x1)), cx1 = CellX(Math.Max(x0, x1));
        int cy0 = CellY(Math.Min(y0, y1)), cy1 = CellY(Math.Max(y0, y1));
        for (int cy = cy0; cy <= cy1; cy++)
        for (int cx = cx0; cx <= cx1; cx++)
        {
            foreach (MapMarker m in buckets[cy * GridSide + cx])
                if (m.Category.Enabled) yield return m;
        }
    }

    private void Load(string path, Dictionary<int, MarkerCategory> categories)
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        foreach (JsonElement c in doc.RootElement.GetProperty("categories").EnumerateArray())
        {
            var fill = new SolidColorBrush(ParseColor(Str(c, "background"), Colors.Gray));
            fill.Freeze();
            var ink = new SolidColorBrush(ParseColor(Str(c, "color"), Colors.White));
            ink.Freeze();
            var ring = new Pen(ink, 1.2);
            ring.Freeze();
            int id = c.GetProperty("id").GetInt32();
            string key = Str(c, "name") ?? $"#{id}", sectionKey = Str(c, "section") ?? OtherSection;
            categories[id] = new MarkerCategory
            {
                Id = id,
                Key = key,
                SectionKey = sectionKey,
                Name = Translations.Of(key),
                Section = Translations.Of(sectionKey),
                Fill = fill,
                Ink = ink,
                Ring = ring,
            };
        }

        foreach (JsonElement m in doc.RootElement.GetProperty("markers").EnumerateArray())
        {
            if (!categories.TryGetValue(m.GetProperty("c").GetInt32(), out MarkerCategory? category)) continue;
            category.Count++;
            markers.Add(new MapMarker
            {
                Category = category,
                X = m.GetProperty("x").GetDouble(),
                Y = m.GetProperty("y").GetDouble(),
                Z = m.TryGetProperty("z", out JsonElement z) ? z.GetDouble() : 0,
                Title = Str(m, "t"),
            });
        }
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static Color ParseColor(string? hex, Color fallback)
    {
        try { return hex is null ? fallback : (Color)ColorConverter.ConvertFromString(hex); }
        catch (FormatException) { return fallback; }
    }

    /// <summary>For benchmarks: switches every category without saving the choice.</summary>
    public void SetEnabledQuietly(bool all)
    {
        foreach (MarkerCategory c in Categories) c.Enabled = all;
    }

    public void SetEnabled(IEnumerable<MarkerCategory> categories, bool enabled)
    {
        foreach (MarkerCategory c in categories) c.Enabled = enabled;
        cfg.EnabledCategories = Categories.Where(c => c.Enabled).Select(c => c.Id).ToList();
        cfg.Save();
        Changed?.Invoke();
    }

    /// <summary>
    /// Draws every enabled marker inside the viewport: plain dots when the map is
    /// zoomed far out, pictogram badges of the given scale otherwise.
    /// </summary>
    /// <param name="world">Two opposite corners of the viewport in world units, so only nearby buckets are visited.</param>
    public void Draw(DrawingContext dc, Func<double, double, Point> toScreen, double width, double height,
        bool badges, double scale, (double X0, double Y0, double X1, double Y1) world)
    {
        double half = badges ? MarkerIcons.BadgeSize * scale / 2 : MarkerIcons.DotSize / 2;
        foreach (MapMarker m in InRect(world.X0, world.Y0, world.X1, world.Y1))
        {
            Point p = toScreen(m.X, m.Y);
            if (p.X < -half || p.Y < -half || p.X > width + half || p.Y > height + half) continue;
            ImageSource? picture = badges ? m.Category.Badge : m.Category.Dot;
            if (picture is not null) dc.DrawImage(picture, new Rect(p.X - half, p.Y - half, half * 2, half * 2));
        }
    }

    /// <summary>The enabled marker closest to a world point, if one is within the given distance (world units).</summary>
    public MapMarker? FindNear(double x, double y, double maxDistance)
    {
        MapMarker? best = null;
        double bestDist = maxDistance * maxDistance;
        foreach (MapMarker m in InRect(x - maxDistance, y - maxDistance, x + maxDistance, y + maxDistance))
        {
            double d = (m.X - x) * (m.X - x) + (m.Y - y) * (m.Y - y);
            if (d <= bestDist) { best = m; bestDist = d; }
        }
        return best;
    }

    /// <summary>The enabled markers closest to a world point, nearest first, with distances in metres.</summary>
    public List<(MapMarker Marker, double Metres)> Nearest(double x, double y, int count)
    {
        return markers
            .Where(m => m.Category.Enabled)
            .Select(m => (Marker: m, Metres: Math.Sqrt((m.X - x) * (m.X - x) + (m.Y - y) * (m.Y - y)) / 100))
            .OrderBy(t => t.Metres)
            .Take(count)
            .ToList();
    }
}

/// <summary>
/// Pictograms for marker categories. They are drawn from the emoji font that
/// ships with Windows, as single-colour outlines, so nothing has to be bundled.
/// </summary>
public static class MarkerIcons
{
    // Several candidates per category: the first one this Windows has a glyph for is used.
    private static readonly Dictionary<string, string[]> ByName = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Abandoned bunkers"] = new[] { "☠" }, ["Bunkers"] = new[] { "☠" }, ["Secret Bunkers"] = new[] { "☠" },
        ["Bunker Hatch Doors"] = new[] { "🚪" }, ["Killboxes"] = new[] { "💣" },
        ["Research Facilities"] = new[] { "🧪", "⚗" }, ["WW2 bunkers"] = new[] { "🧱", "⛨" },
        ["Aircraft spawns"] = new[] { "✈" }, ["Boat spawns"] = new[] { "⛵" }, ["Paddle spawns"] = new[] { "🛶", "⛵" },
        ["RIB spawns"] = new[] { "🚤" }, ["Motorbike & bicycle spawns"] = new[] { "🚲" },
        ["Vehicle spawns"] = new[] { "🚗" }, ["Wheelbarrow spawns"] = new[] { "🛒" },
        ["Animal feeders"] = new[] { "🌾" }, ["ATM"] = new[] { "💵" }, ["Big Shipwrecks"] = new[] { "🚢" },
        ["Small Shipwrecks"] = new[] { "🚢" }, ["Bookshelves"] = new[] { "📚" }, ["Caves"] = new[] { "⛰" },
        ["Underwater Caves"] = new[] { "🌊" }, ["Decorative fountains"] = new[] { "⛲" },
        ["Drill press / Lathe"] = new[] { "⚙" }, ["Fig trees"] = new[] { "🌳" }, ["Olive trees"] = new[] { "🌿" },
        ["Fishing spots"] = new[] { "🎣" }, ["Sardines"] = new[] { "🐟" }, ["Hunting Camps"] = new[] { "⛺" },
        ["Propane Tank"] = new[] { "🔥" }, ["Red Toolboxes"] = new[] { "🧰", "🔧" },
        ["Rose hip / dog rose"] = new[] { "🌹" }, ["Small Docks"] = new[] { "⚓" },
        ["Apple trees"] = new[] { "🍎" }, ["Pear trees"] = new[] { "🍐" }, ["Broccoli"] = new[] { "🥦", "🌿" },
        ["Cabbages"] = new[] { "🥬", "🌿" }, ["Carrots"] = new[] { "🥕" }, ["Parsnip"] = new[] { "🥕" },
        ["Cherry trees"] = new[] { "🍒" }, ["Corn fields"] = new[] { "🌽" }, ["Cucumbers"] = new[] { "🥒" },
        ["Date palms"] = new[] { "🌴" }, ["Grapevines"] = new[] { "🍇" }, ["Onions"] = new[] { "🧅", "🌱" },
        ["Potatoes"] = new[] { "🥔" }, ["Strawberries"] = new[] { "🍓" }, ["Sunflower fields"] = new[] { "🌻" },
        ["Watermelons"] = new[] { "🍉" },
        ["Armory"] = new[] { "🛡" }, ["Fishing Supplies"] = new[] { "🎣" }, ["General Goods"] = new[] { "📦" },
        ["Hairdresser"] = new[] { "✂" }, ["Hospital"] = new[] { "🏥" }, ["Hunter's Grotto"] = new[] { "🦌", "🐗" },
        ["Mechanic"] = new[] { "🔧" }, ["Saloon"] = new[] { "🍸" },
        ["Bars"] = new[] { "🍴" }, ["Pubs"] = new[] { "🍺" }, ["Restaurants"] = new[] { "🍲", "🍴" },
        ["Car garages"] = new[] { "🚘", "🚗" }, ["Churches"] = new[] { "⛪" }, ["Clubs"] = new[] { "🎵" },
        ["Food Shop"] = new[] { "🛒" }, ["Gas stations"] = new[] { "⛽" }, ["Gun Shops"] = new[] { "🔫" },
        ["Hunting Shops"] = new[] { "🎯" }, ["Hunting Towers"] = new[] { "🗼" },
        ["Industrial storage silos"] = new[] { "🏭" }, ["Lighthouses"] = new[] { "💡" },
        ["Log Cabin"] = new[] { "🏠" }, ["Storage shed"] = new[] { "🏠" },
        ["Military Hangars"] = new[] { "🎖" }, ["Military Warehouses"] = new[] { "🎖" },
        ["Mine entrances"] = new[] { "⛏" }, ["Pharmacies"] = new[] { "💊" }, ["Police stations"] = new[] { "🚨" },
        ["Schools"] = new[] { "🎓" }, ["Vehicle repair shops"] = new[] { "🔧" }, ["Warehouses"] = new[] { "🏢" },
        ["Workshops"] = new[] { "🔨" },
        ["Bricks"] = new[] { "🧱", "🔨" }, ["Cement bags"] = new[] { "🔨" }, ["Gravel bags"] = new[] { "🔨" },
        ["Logs"] = new[] { "🪵", "🌲" }, ["Pile of planks"] = new[] { "🔨" },
        ["Depleted Uranium Crates"] = new[] { "☢" }, ["Hazmat Suit Lockers"] = new[] { "☢" },
        ["Radiation Equipment Lockers"] = new[] { "☢" }, ["Graphite"] = new[] { "◆" },
        ["Fountains"] = new[] { "⛲" }, ["Hand water pumps"] = new[] { "🚰" }, ["Natural springs"] = new[] { "💧" },
        ["Water dispensers"] = new[] { "🚰" }, ["Wells"] = new[] { "💧" },
        ["Krsko POIs"] = new[] { "★" }, ["Novigrad POIs"] = new[] { "★" }, ["Samobor POIs"] = new[] { "★" },
        ["Outposts"] = new[] { "💰" }, ["Points of interest"] = new[] { "📍", "★" }, ["Villages"] = new[] { "🏠" },
        ["Lockers"] = new[] { "🔒" }, ["Medical Containers"] = new[] { "✚" },
        ["Phone Booths"] = new[] { "☎" }, ["Quest Boards"] = new[] { "📋" }, ["Quest books"] = new[] { "📖" },
        ["Quest Mailboxes"] = new[] { "✉" },
    };

    private static readonly Typeface Emoji = new("Segoe UI Emoji");
    private static readonly Typeface Symbol = new("Segoe UI Symbol");
    private static readonly Pen Outline = MakeOutline();

    private static Pen MakeOutline()
    {
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(0xD0, 0, 0, 0)), 1.5);
        pen.Freeze();
        return pen;
    }

    /// <summary>On-screen size of a badge at scale 1, and of a dot, in device-independent pixels.</summary>
    public const double BadgeSize = 23, DotSize = 9;

    /// <summary>The badge and the dot for a category, rendered once at double resolution.</summary>
    public static (ImageSource Badge, ImageSource Dot) BuildPictures(MarkerCategory category)
    {
        var dot = new DrawingGroup();
        using (DrawingContext dc = dot.Open())
            dc.DrawEllipse(category.Fill, category.Ring, new Point(0, 0), 3.5, 3.5);
        return (Rasterise(BuildBadge(category), BadgeSize), Rasterise(dot, DotSize));
    }

    /// <summary>Renders a drawing centred on the origin into a square bitmap, two pixels per unit.</summary>
    internal static ImageSource Rasterise(Drawing drawing, double size)
    {
        const double pixelsPerUnit = 2;
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(pixelsPerUnit, pixelsPerUnit));
            dc.PushTransform(new TranslateTransform(size / 2, size / 2));
            dc.DrawDrawing(drawing);
        }
        int pixels = (int)Math.Ceiling(size * pixelsPerUnit);
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(pixels, pixels, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static Drawing BuildBadge(MarkerCategory category)
    {
        const double radius = 10, glyphBox = 12;
        var group = new DrawingGroup();
        using (DrawingContext dc = group.Open())
        {
            dc.DrawEllipse(category.Fill, Outline, new Point(0, 0), radius, radius);
            Geometry? glyph = ByName.TryGetValue(category.Key, out string[]? candidates) ? FirstGlyph(candidates) : null;
            if (glyph is not null)
            {
                Rect b = glyph.Bounds;
                double scale = glyphBox / Math.Max(b.Width, b.Height);
                var fit = new TransformGroup();
                fit.Children.Add(new TranslateTransform(-(b.X + b.Width / 2), -(b.Y + b.Height / 2)));
                fit.Children.Add(new ScaleTransform(scale, scale));
                dc.PushTransform(fit);
                dc.DrawGeometry(category.Ink, null, glyph);
                dc.Pop();
            }
        }
        group.Freeze();
        return group;
    }

    private static Geometry? FirstGlyph(string[] candidates)
    {
        foreach (string text in candidates)
        {
            foreach (Typeface face in new[] { Emoji, Symbol })
            {
                if (!face.TryGetGlyphTypeface(out GlyphTypeface? glyphs)) continue;
                if (!glyphs.CharacterToGlyphMap.ContainsKey(char.ConvertToUtf32(text, 0))) continue;
                var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    face, 32, Brushes.Black, 1.0);
                Geometry outline = formatted.BuildGeometry(new Point(0, 0));
                if (outline.Bounds.IsEmpty || outline.Bounds.Width < 1) continue;
                outline.Freeze();
                return outline;
            }
        }
        return null;
    }
}
