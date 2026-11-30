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
    public string Name { get; init; } = "";
    public string Section { get; init; } = "";
    public Brush Fill { get; init; } = Brushes.Gray;
    public Brush Ink { get; init; } = Brushes.White;
    public Pen Ring { get; init; } = new(Brushes.White, 1);
    public bool Enabled { get; set; }
    public int Count { get; set; }
    /// <summary>A round badge with the category's pictogram, centred on the origin, 20 px across.</summary>
    public Drawing Badge { get; set; } = new DrawingGroup();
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
        Categories = categories.Values
            .OrderBy(c => c.Section == OtherSection ? 1 : 0) // the catch-all section goes last
            .ThenBy(c => c.Section, StringComparer.Ordinal)
            .ThenBy(c => c.Name, StringComparer.Ordinal)
            .ToList();

        HashSet<int>? saved = cfg.EnabledCategories is null ? null : new HashSet<int>(cfg.EnabledCategories);
        foreach (MarkerCategory c in Categories)
        {
            c.Enabled = saved is null ? !SectionsOffByDefault.Contains(c.Section) : saved.Contains(c.Id);
            c.Badge = MarkerIcons.BuildBadge(c);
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
            categories[id] = new MarkerCategory
            {
                Id = id,
                Name = Str(c, "name") ?? $"#{id}",
                Section = Str(c, "section") ?? OtherSection,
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
    public void Draw(DrawingContext dc, Func<double, double, Point> toScreen, double width, double height,
        bool badges, double scale)
    {
        double reach = badges ? 12 * scale : 4;
        foreach (MapMarker m in markers)
        {
            if (!m.Category.Enabled) continue;
            Point p = toScreen(m.X, m.Y);
            if (p.X < -reach || p.Y < -reach || p.X > width + reach || p.Y > height + reach) continue;
            if (!badges)
            {
                dc.DrawEllipse(m.Category.Fill, m.Category.Ring, p, 3.5, 3.5);
                continue;
            }
            dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, p.X, p.Y));
            dc.DrawDrawing(m.Category.Badge);
            dc.Pop();
        }
    }

    /// <summary>The enabled marker closest to a screen point, if one is within reach.</summary>
    public MapMarker? FindNear(Func<double, double, Point> toScreen, Point at, double maxPixels)
    {
        MapMarker? best = null;
        double bestDist = maxPixels * maxPixels;
        foreach (MapMarker m in markers)
        {
            if (!m.Category.Enabled) continue;
            Point p = toScreen(m.X, m.Y);
            double d = (p.X - at.X) * (p.X - at.X) + (p.Y - at.Y) * (p.Y - at.Y);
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

    public static Drawing BuildBadge(MarkerCategory category)
    {
        const double radius = 10, glyphBox = 12;
        var group = new DrawingGroup();
        using (DrawingContext dc = group.Open())
        {
            dc.DrawEllipse(category.Fill, Outline, new Point(0, 0), radius, radius);
            Geometry? glyph = ByName.TryGetValue(category.Name, out string[]? candidates) ? FirstGlyph(candidates) : null;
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
