using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;

namespace ScumMap;

/// <summary>A marker the user put on the map: a pictogram in one of a few colours.</summary>
public sealed class UserMarker
{
    public string Icon { get; set; } = "";
    public int Color { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    /// <summary>Switched off in the panel: kept, but not drawn.</summary>
    public bool Hidden { get; set; }
}

/// <summary>Pictograms for the user's own markers (outlines in UserIconData.cs) and their colours.</summary>
public static partial class UserIcons
{
    /// <summary>On-screen size of a marker at scale 1, in device-independent pixels.</summary>
    public const double Size = 28;

    /// <summary>Badge colour and the colour of the pictogram on it.</summary>
    public static readonly (Brush Fill, Brush Ink)[] Colors =
    {
        (Ui.Make(0xFF, 0xE8, 0xB9, 0x23), Ui.Make(0xFF, 0x14, 0x14, 0x14)), // yellow
        (Ui.Make(0xFF, 0xE5, 0x39, 0x35), Brushes.White),                   // red
        (Ui.Make(0xFF, 0x43, 0xA0, 0x47), Brushes.White),                   // green
        (Ui.Make(0xFF, 0x2F, 0x80, 0xFF), Brushes.White),                   // blue
        (Ui.Make(0xFF, 0x8E, 0x44, 0xC9), Brushes.White),                   // purple
        (Ui.Make(0xFF, 0xF2, 0xF2, 0xF2), Ui.Make(0xFF, 0x14, 0x14, 0x14)), // white
    };

    private static readonly Dictionary<string, int> Index = BuildIndex();
    private static readonly Dictionary<(int Icon, int Color), ImageSource> Cache = new();
    private static readonly Pen Outline = MapView.FrozenPen(Color.FromArgb(0xE0, 0, 0, 0), 1.6);

    private static Dictionary<string, int> BuildIndex()
    {
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < All.Length; i++) index[All[i].Key] = i;
        return index;
    }

    public static string NameOf(string key) => Index.TryGetValue(key, out int i) ? All[i].Name : "Мітка";

    /// <summary>The round badge for a pictogram in a colour, drawn once and kept.</summary>
    public static ImageSource Badge(string key, int color)
    {
        int icon = Index.TryGetValue(key, out int found) ? found : -1;
        color = Math.Clamp(color, 0, Colors.Length - 1);
        if (Cache.TryGetValue((icon, color), out ImageSource? ready)) return ready;

        const double radius = 12.5, box = 16;
        (Brush fill, Brush ink) = Colors[color];
        var group = new DrawingGroup();
        using (DrawingContext dc = group.Open())
        {
            dc.DrawEllipse(fill, Outline, new Point(0, 0), radius, radius);
            if (icon >= 0)
            {
                // "F1": SVG fills by the non-zero rule, not WPF's default even-odd.
                Geometry glyph = Geometry.Parse("F1 " + All[icon].Path);
                Rect b = glyph.Bounds;
                double scale = box / Math.Max(b.Width, b.Height);
                var fit = new TransformGroup();
                fit.Children.Add(new TranslateTransform(-(b.X + b.Width / 2), -(b.Y + b.Height / 2)));
                fit.Children.Add(new ScaleTransform(scale, scale));
                dc.PushTransform(fit);
                dc.DrawGeometry(ink, null, glyph);
                dc.Pop();
            }
        }
        group.Freeze();
        return Cache[(icon, color)] = MarkerIcons.Rasterise(group, Size);
    }
}

/// <summary>A named set of the user's markers that is shown or hidden as one, e.g. one per server.</summary>
public sealed class UserGroup
{
    public string Name { get; set; } = "";
    /// <summary>Only read from files of version 0.2.0, where a group was shown or hidden as a whole.</summary>
    public bool? Visible { get; set; }
    public List<UserMarker> Markers { get; set; } = new();
}

/// <summary>The user's own markers in their groups, kept in usermarkers.json beside the program.</summary>
public sealed class UserMarkers
{
    private sealed class Stored
    {
        public int Active { get; set; }
        public List<UserGroup> Groups { get; set; } = new();
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };
    private readonly string path;

    public Config Cfg { get; }
    private readonly List<UserGroup> groups = new();

    public IReadOnlyList<UserGroup> Groups => groups;
    /// <summary>The group new markers go into.</summary>
    public UserGroup Active { get; private set; }
    public event Action? Changed;

    public UserMarkers(Config cfg, string? file = null)
    {
        Cfg = cfg;
        path = file ?? Path.Combine(AppContext.BaseDirectory, "usermarkers.json");
        int active = 0;
        try
        {
            if (File.Exists(path))
            {
                string text = File.ReadAllText(path);
                if (text.TrimStart().StartsWith('['))
                {
                    // The first version kept one plain list.
                    var old = JsonSerializer.Deserialize<List<UserMarker>>(text) ?? new List<UserMarker>();
                    groups.Add(new UserGroup { Name = "Мої мітки", Visible = cfg.ShowUserMarkers, Markers = old });
                }
                else if (JsonSerializer.Deserialize<Stored>(text) is Stored stored)
                {
                    groups.AddRange(stored.Groups.Where(g => g is not null));
                    active = stored.Active;
                }
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            // An unreadable file costs the markers, not the program.
            groups.Clear();
        }
        if (groups.Count == 0) groups.Add(new UserGroup { Name = "Мої мітки" });
        foreach (UserGroup g in groups)
        {
            g.Markers ??= new List<UserMarker>();
            if (g.Visible == false) g.Markers.ForEach(m => m.Hidden = true);
            g.Visible = null;
        }
        Active = groups[Math.Clamp(active, 0, groups.Count - 1)];
    }

    public static string Label(UserMarker m) => UserIcons.NameOf(m.Icon);

    /// <summary>Puts a marker into the active group.</summary>
    public void Add(string icon, int color, double x, double y)
    {
        Active.Markers.Add(new UserMarker { Icon = icon, Color = color, X = x, Y = y });
        Save();
    }

    public void Remove(UserMarker marker)
    {
        foreach (UserGroup g in groups)
            if (g.Markers.Remove(marker)) { Save(); return; }
    }

    public void SetVisible(UserMarker marker, bool visible)
    {
        marker.Hidden = !visible;
        Save();
    }

    /// <summary>Shows or hides every marker of a group.</summary>
    public void SetVisible(UserGroup group, bool visible)
    {
        group.Markers.ForEach(m => m.Hidden = !visible);
        Save();
    }

    public void SetActive(UserGroup group)
    {
        Active = group;
        Save();
    }

    /// <summary>Adds an empty group and makes it the one new markers go into.</summary>
    public void AddGroup()
    {
        int n = groups.Count + 1;
        while (groups.Any(g => g.Name == $"Група {n}")) n++;
        var group = new UserGroup { Name = $"Група {n}" };
        groups.Add(group);
        Active = group;
        Save();
    }

    /// <summary>Removes a group with its markers. The last group is only emptied.</summary>
    public void RemoveGroup(UserGroup group)
    {
        if (groups.Count == 1) group.Markers.Clear();
        else
        {
            groups.Remove(group);
            if (ReferenceEquals(Active, group)) Active = groups[0];
        }
        Save();
    }

    public void Rename(UserGroup group, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name == group.Name) return;
        group.Name = name.Length > 40 ? name[..40] : name;
        Save();
    }

    private void Save()
    {
        try
        {
            var stored = new Stored { Active = groups.IndexOf(Active), Groups = groups };
            File.WriteAllText(path, JsonSerializer.Serialize(stored, Json));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* stays in memory for this run */ }
        Changed?.Invoke();
    }

    private IEnumerable<UserMarker> Shown => groups.SelectMany(g => g.Markers).Where(m => !m.Hidden);

    public void Draw(DrawingContext dc, Func<double, double, Point> toScreen, double width, double height, double scale)
    {
        double half = UserIcons.Size * scale / 2;
        foreach (UserMarker m in Shown)
        {
            Point p = toScreen(m.X, m.Y);
            if (p.X < -half || p.Y < -half || p.X > width + half || p.Y > height + half) continue;
            dc.DrawImage(UserIcons.Badge(m.Icon, m.Color), new Rect(p.X - half, p.Y - half, half * 2, half * 2));
        }
    }

    /// <summary>The visible marker closest to a world point, if one is within the given distance (world units).</summary>
    public UserMarker? FindNear(double x, double y, double maxDistance)
    {
        return Shown
            .Select(m => (Marker: m, Dist: (m.X - x) * (m.X - x) + (m.Y - y) * (m.Y - y)))
            .Where(t => t.Dist <= maxDistance * maxDistance)
            .OrderBy(t => t.Dist)
            .Select(t => t.Marker)
            .FirstOrDefault();
    }
}
