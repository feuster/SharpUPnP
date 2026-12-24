using System.Globalization;
using System.Text.RegularExpressions;

namespace Upnp.Core;

/// <summary>Durations in the UPnP form H+:MM:SS[.F+] or H+:MM:SS.F0/F1.</summary>
public static partial class UpnpDuration
{
    [GeneratedRegex(@"^([0-9]{1,6}):([0-5]?[0-9]):([0-5]?[0-9])(?:\.([0-9]{1,20})(?:/([0-9]{1,9}))?)?$")]
    private static partial Regex Pattern();

    /// <summary>Parses a duration. Returns false for "NOT_IMPLEMENTED" and other text.</summary>
    public static bool TryParse(string? text, out TimeSpan value)
    {
        value = default;
        var match = Pattern().Match(text?.Trim() ?? "");
        if (!match.Success) return false;

        double Number(int group) => double.Parse(match.Groups[group].ValueSpan, CultureInfo.InvariantCulture);

        double fraction = 0;
        if (match.Groups[5].Success)
        {
            if (Number(4) >= Number(5)) return false;
            fraction = Number(4) / Number(5);
        }
        else if (match.Groups[4].Success)
        {
            fraction = Number(4) / Math.Pow(10, match.Groups[4].Length);
        }

        // In ticks: seconds as a double can end a hair below the millisecond and lose it.
        value = TimeSpan.FromTicks((long)(Number(1) * 3600 + Number(2) * 60 + Number(3)) * TimeSpan.TicksPerSecond
            + (long)Math.Round(fraction * TimeSpan.TicksPerSecond));
        return true;
    }

    /// <summary>Formats a duration; negative values become zero.</summary>
    public static string Format(TimeSpan value)
    {
        if (value < TimeSpan.Zero) value = TimeSpan.Zero;
        var text = string.Create(CultureInfo.InvariantCulture,
            $"{(long)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}");
        return value.Milliseconds == 0
            ? text
            : string.Create(CultureInfo.InvariantCulture, $"{text}.{value.Milliseconds:000}");
    }
}
