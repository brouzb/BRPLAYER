using System.Globalization;

namespace BRPLAYER.Helpers;

public static class TimeFormatter
{
    public static string FormatDuration(double totalSeconds)
    {
        if (double.IsNaN(totalSeconds) || double.IsInfinity(totalSeconds) || totalSeconds < 0)
            totalSeconds = 0;

        var ts = TimeSpan.FromSeconds(Math.Floor(totalSeconds));
        int totalHours = (int)ts.TotalHours;
        return totalHours > 0
            ? $"{totalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}"
            : $"{ts.Minutes:D2}:{ts.Seconds:D2}";
    }

    public static string FormatCourseDuration(double totalSeconds)
    {
        if (double.IsNaN(totalSeconds) || double.IsInfinity(totalSeconds) || totalSeconds < 0)
            totalSeconds = 0;

        var ts = TimeSpan.FromSeconds(Math.Floor(totalSeconds));
        int totalHours = (int)ts.TotalHours;
        return totalHours > 0
            ? $"{totalHours}h {ts.Minutes:D2}m {ts.Seconds:D2}s"
            : $"{ts.Minutes}m {ts.Seconds:D2}s";
    }

    public static string FormatPercent(double percent)
    {
        if (double.IsNaN(percent) || double.IsInfinity(percent))
            percent = 0;
        double clamped = Math.Clamp(percent, 0.0, 100.0);
        return clamped.ToString("0.0", CultureInfo.InvariantCulture) + "%";
    }
}
