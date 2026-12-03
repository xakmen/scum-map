using System;

namespace ScumMap;

/// <summary>What the panels need from the rest of the program.</summary>
public sealed class Services
{
    public required Config Cfg { get; init; }
    public required MarkerStore Markers { get; init; }
    public required UserMarkers Custom { get; init; }
    public required Navigator Nav { get; init; }
    public required MapView Player { get; init; }
    public required Updater Updater { get; init; }
    public required Party Party { get; init; }

    /// <summary>Call after changing a setting: applies it at once and saves shortly after.</summary>
    public Action SettingsChanged { get; set; } = () => { };
    /// <summary>Starts the mode in which the minimap can be dragged and resized.</summary>
    public Action MoveMinimap { get; set; } = () => { };
    /// <summary>Hands the next physical key press to the callback instead of the game logic.</summary>
    public Action<Action<int>> CaptureKey { get; set; } = _ => { };
    /// <summary>
    /// Hands the next key combination (modifiers in the high word, see Config) to the callback;
    /// zero means it was cancelled with Escape.
    /// </summary>
    public Action<Action<int>> CaptureHotkey { get; set; } = _ => { };
    /// <summary>Closes the program, e.g. to let an update replace its files.</summary>
    public Action Quit { get; set; } = () => { };
}
