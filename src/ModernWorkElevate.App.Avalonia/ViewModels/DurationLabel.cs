namespace ModernWorkElevate.AppAvalonia.ViewModels;

/// <summary>"2h", "1h 30m", "45m" — how long an activation was asked for.</summary>
internal static class DurationLabel
{
    /// <summary>Formats <paramref name="duration"/> in hours and minutes.</summary>
    public static string Format(TimeSpan duration)
        => duration.TotalHours >= 1
            ? duration.Minutes == 0 ? $"{(int)duration.TotalHours}h" : $"{(int)duration.TotalHours}h {duration.Minutes}m"
            : $"{duration.Minutes}m";
}
