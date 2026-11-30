using System.Globalization;
using System.Text.RegularExpressions;

namespace ScumMap;

/// <summary>One position sample from the game. Units are Unreal units (cm).</summary>
public readonly record struct Location(double X, double Y, double Z, double? Yaw);

public static class LocationParser
{
    private const string Num = @"(-?\d+(?:\.\d+)?)";

    // {X=1.0 Y=2.0 Z=3.0|P=0 Y=90 R=0}  or  X=1.0 Y=2.0 Z=3.0
    private static readonly Regex Labelled = new(
        $@"X\s*=\s*{Num}[\s,]+Y\s*=\s*{Num}[\s,]+Z\s*=\s*{Num}(?:\s*\|\s*P\s*=\s*{Num}[\s,]+Y\s*=\s*{Num})?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // #Teleport 1.0 2.0 3.0 [yaw]
    private static readonly Regex Teleport = new(
        $@"#\s*Teleport\s+{Num}[\s,]+{Num}[\s,]+{Num}(?:[\s,]+{Num})?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // The whole clipboard is nothing but 3 or 4 numbers.
    private static readonly Regex Bare = new(
        $@"^\s*{Num}[\s,]+{Num}[\s,]+{Num}(?:[\s,]+{Num})?\s*$",
        RegexOptions.Compiled);

    public static bool TryParse(string? text, out Location location)
    {
        location = default;
        if (string.IsNullOrWhiteSpace(text) || text.Length > 300) return false;

        Match m = Labelled.Match(text);
        if (m.Success)
        {
            // Group 5 is the yaw (the "Y" after "P=").
            location = Build(m, yawGroup: 5);
            return true;
        }

        m = Teleport.Match(text);
        if (!m.Success) m = Bare.Match(text);
        if (!m.Success) return false;

        location = Build(m, yawGroup: 4);
        return true;
    }

    private static Location Build(Match m, int yawGroup)
    {
        double? yaw = m.Groups[yawGroup].Success ? D(m.Groups[yawGroup].Value) : null;
        return new Location(D(m.Groups[1].Value), D(m.Groups[2].Value), D(m.Groups[3].Value), yaw);
    }

    private static double D(string s) => double.Parse(s, CultureInfo.InvariantCulture);
}
