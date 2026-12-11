using System.Globalization;

namespace Lefuge.Core;

/// <summary>Parses and formats time positions such as "01:02:03.500", "02:03" or "123.5".</summary>
public static class TimeCode
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static bool TryParse(string? text, out TimeSpan value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var parts = text.Trim().Split(':');
        if (parts.Length > 3) return false;

        if (!decimal.TryParse(parts[^1], NumberStyles.AllowDecimalPoint, Inv, out var seconds)) return false;

        long minutes = 0, hours = 0;
        if (parts.Length >= 2)
        {
            if (!long.TryParse(parts[^2], NumberStyles.None, Inv, out minutes)) return false;
            if (seconds >= 60) return false;
        }
        if (parts.Length == 3)
        {
            if (!long.TryParse(parts[0], NumberStyles.None, Inv, out hours)) return false;
            if (minutes >= 60) return false;
        }
        if (hours > 9999 || minutes > 9999 * 60 || seconds > 9999m * 3600) return false;

        var totalSeconds = hours * 3600 + minutes * 60 + seconds;
        value = TimeSpan.FromTicks((long)decimal.Round(totalSeconds * TimeSpan.TicksPerSecond));
        return true;
    }

    /// <summary>Formats as hh:mm:ss.fff for display.</summary>
    public static string Format(TimeSpan value)
    {
        if (value < TimeSpan.Zero) value = TimeSpan.Zero;
        return $"{(long)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}.{value.Milliseconds:000}";
    }

    /// <summary>Formats as plain seconds for ffmpeg, e.g. "83.5".</summary>
    public static string ToFfmpegSeconds(TimeSpan value) =>
        ((decimal)value.Ticks / TimeSpan.TicksPerSecond).ToString("0.######", Inv);
}
