using System;
using System.IO;

namespace ScumMap;

/// <summary>Diagnostics for "Debug": true in config.json; lines go to tracker.log beside the program.</summary>
public static class Log
{
    public static void Write(Config cfg, string line)
    {
        if (!cfg.Debug) return;
        try
        {
            File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "tracker.log"),
                $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
        }
        catch (IOException) { /* diagnostics only */ }
    }
}
