using System;
using System.IO;
using System.Text.Json;

namespace ScumMap;

/// <summary>User settings, stored as config.json next to the executable.</summary>
public sealed class Config
{
    // --- Tracking ---
    /// <summary>Virtual-key code of SCUM's "Copy Location" binding. 0x6F = NumPad /.</summary>
    public int CopyKeyVk { get; set; } = 0x6F;
    /// <summary>Virtual-key code of SCUM's chat key. 0x54 = T.</summary>
    public int ChatKeyVk { get; set; } = 0x54;
    /// <summary>Virtual-key code of SCUM's map key; it also opens the full-screen map. 0x4D = M.</summary>
    public int MapKeyVk { get; set; } = 0x4D;
    /// <summary>Cover the game's own map screen with the full-screen map.</summary>
    public bool FullMapEnabled { get; set; } = true;
    /// <summary>How often the copy key is pressed, in milliseconds.</summary>
    public int IntervalMs { get; set; } = 250;
    /// <summary>The key is only sent when the focused window belongs to a process whose name starts with this.</summary>
    public string GameProcessPrefix { get; set; } = "SCUM";

    // --- Window ---
    public double WindowX { get; set; } = 40;
    public double WindowY { get; set; } = 40;
    public double WindowSize { get; set; } = 320;
    public double Opacity { get; set; } = 0.9;
    public bool Round { get; set; } = true;
    /// <summary>When locked, the minimap ignores the mouse (clicks go to the game).</summary>
    public bool Locked { get; set; } = true;
    /// <summary>Hide the minimap while the game shows a mouse pointer (inventory, map, menus).</summary>
    public bool HideWhenCursorVisible { get; set; } = true;
    /// <summary>
    /// Draw on the processor rather than the graphics card. The game keeps the card busy,
    /// and windows drawn through it then stall for seconds at a time.
    /// </summary>
    public bool SoftwareRendering { get; set; } = true;
    /// <summary>Writes key-press and reply counts to tracker.log next to the executable.</summary>
    public bool Debug { get; set; } = false;

    // --- Map ---
    /// <summary>Map image file. Relative paths are resolved next to the executable.</summary>
    public string MapImage { get; set; } = "map.jpg";
    /// <summary>World metres shown across the minimap.</summary>
    public double ViewMeters { get; set; } = 1500;
    /// <summary>World coordinates (Unreal units) covered by the map image edges.</summary>
    public double WorldLeftX { get; set; } = 619200;
    public double WorldRightX { get; set; } = -904800;
    public double WorldTopY { get; set; } = 619200;
    public double WorldBottomY { get; set; } = -904800;
    /// <summary>
    /// Folder of tile levels covering the same area as the map image. Each subfolder is named by
    /// its number of tiles per side (2, 4, 8, 16) and holds files named "{x}_{y}.webp".
    /// </summary>
    public string TilesDir { get; set; } = "tiles";
    /// <summary>Ids of the marker categories that are shown; null means the built-in defaults.</summary>
    public System.Collections.Generic.List<int>? EnabledCategories { get; set; }
    /// <summary>Show markers on the small minimap too.</summary>
    public bool MarkersOnMinimap { get; set; } = true;
    /// <summary>Navigation target in world units; null when none is set.</summary>
    public double? WaypointX { get; set; }
    public double? WaypointY { get; set; }
    /// <summary>Travel speeds used to choose the fastest route, in km/h.</summary>
    public double SpeedPavedKmh { get; set; } = 60;
    public double SpeedDirtKmh { get; set; } = 35;
    public double SpeedOffRoadKmh { get; set; } = 8;
    public double SpeedWaterKmh { get; set; } = 1.5;
    public double SpeedWalkKmh { get; set; } = 7;
    /// <summary>
    /// The player's own usual pace on foot and at the wheel, measured as they move (0 = not measured yet).
    /// Travel time is worked out from these; the speeds above only tell the route search which roads to prefer.
    /// </summary>
    /// <summary>Reaching the navigation target takes it off the map.</summary>
    public bool ClearTargetOnArrival { get; set; } = true;
    public double LearnedWalkKmh { get; set; } = 0;
    public double LearnedDriveKmh { get; set; } = 0;
    /// <summary>"vehicle" routes along roads; "walk" points straight at the target.</summary>
    public string NavMode { get; set; } = "vehicle";

    // --- Full map side panels ---
    /// <summary>The minimap turns with the view so that "ahead" is always up; otherwise north is up and the arrow turns.</summary>
    public bool RotateMinimap { get; set; } = false;
    public bool ShowMarkersPanel { get; set; } = true;
    public bool ShowMenuPanel { get; set; } = true;
    /// <summary>Zoomed all the way out, the full map shows the game's own map with only the markers drawn over it.</summary>
    public bool GameMapWhenZoomedOut { get; set; } = true;

    // --- Global hotkeys: modifiers (1 Alt, 2 Ctrl, 4 Shift) in the high word, the key's virtual code in the low one ---
    public int HotkeyToggle { get; set; } = (3 << 16) | 0x4D;  // Ctrl+Alt+M
    public int HotkeyMove { get; set; } = (3 << 16) | 0x4C;    // Ctrl+Alt+L
    public int HotkeyZoomIn { get; set; } = (3 << 16) | 0x21;  // Ctrl+Alt+PgUp
    public int HotkeyZoomOut { get; set; } = (3 << 16) | 0x22; // Ctrl+Alt+PgDn

    // --- The user's own markers ---
    /// <summary>Only read when taking over markers saved by version 0.1; groups keep their own switch now.</summary>
    public bool ShowUserMarkers { get; set; } = true;
    /// <summary>Index of the colour last picked for a new marker.</summary>
    public int UserMarkerColor { get; set; } = 0;

    // --- Group: friends who see each other on the map ---
    /// <summary>Address of the group server; empty uses the one built into the program.</summary>
    public string PartyServer { get; set; } = "";
    /// <summary>Code of the group the program is in; it goes back into it when started.</summary>
    public string PartyCode { get; set; } = "";
    /// <summary>The name and arrow colour the others see.</summary>
    public string PartyName { get; set; } = "";
    public int PartyColor { get; set; } = -1;
    /// <summary>Tell the group where the player is; off, the player only watches.</summary>
    public bool PartyShare { get; set; } = true;
    /// <summary>Draw the others' navigation targets and the routes to them.</summary>
    public bool PartyRoutes { get; set; } = true;
    /// <summary>Random, made once: lets the server tell this program reconnecting from a newcomer. Never shown to others.</summary>
    public string PartyKey { get; set; } = "";

    // --- Updates ---
    /// <summary>GitHub repository "owner/name" to update from; empty uses the one built into the program.</summary>
    public string UpdateRepo { get; set; } = "";
    public bool AutoCheckUpdates { get; set; } = true;
    /// <summary>Added to the game's yaw to get "degrees clockwise from map-up".</summary>
    public double YawOffset { get; set; } = 0;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static string FilePath => Path.Combine(AppContext.BaseDirectory, "config.json");

    public static Config Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath), Json) ?? new Config();
        }
        catch (Exception)
        {
            // A broken config must not stop the app; keep the file and run on defaults.
            return new Config { saveDisabled = true };
        }
        return new Config();
    }

    private bool saveDisabled;

    /// <summary>Default settings that are never written to disk, for developer checks.</summary>
    public static Config Unsaved() => new() { saveDisabled = true };

    public void Save()
    {
        if (saveDisabled) return;
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json)); }
        catch (Exception) { /* read-only folder: settings just don't persist */ }
    }

    public string ResolveMapPath() => Resolve(MapImage);
    public string ResolveTilesDir() => Resolve(TilesDir);

    private static string Resolve(string path) =>
        Path.IsPathRooted(path) ? path : Path.Combine(AppContext.BaseDirectory, path);
}
