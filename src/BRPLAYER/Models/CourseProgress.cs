using BRPLAYER.Helpers;

namespace BRPLAYER.Models;

/// <summary>
/// Exact time & percentage metrics for both horizontal progress sliders:
/// 1) Current Media Item   2) Entire Course / Playlist.
/// </summary>
public sealed record CourseProgress(
    double VideoWatchedSeconds,
    double VideoDurationSeconds,
    double CourseWatchedSeconds,
    double CourseDurationSeconds,
    int CompletedItemsCount,
    int TotalItemsCount)
{
    public static CourseProgress Empty { get; } = new(0, 0, 0, 0, 0, 0);

    public double VideoRemainingSeconds => Math.Max(0.0, VideoDurationSeconds - VideoWatchedSeconds);
    public double VideoWatchedPercent => VideoDurationSeconds > 0.01
        ? Math.Clamp((VideoWatchedSeconds / VideoDurationSeconds) * 100.0, 0.0, 100.0)
        : 0.0;
    public double VideoRemainingPercent => VideoDurationSeconds > 0.01
        ? Math.Clamp(100.0 - VideoWatchedPercent, 0.0, 100.0)
        : 0.0;

    public double CourseRemainingSeconds => Math.Max(0.0, CourseDurationSeconds - CourseWatchedSeconds);
    public double CourseWatchedPercent => CourseDurationSeconds > 0.01
        ? Math.Clamp((CourseWatchedSeconds / CourseDurationSeconds) * 100.0, 0.0, 100.0)
        : (TotalItemsCount > 0 ? Math.Clamp((CompletedItemsCount * 100.0) / TotalItemsCount, 0.0, 100.0) : 0.0);
    public double CourseRemainingPercent => (CourseDurationSeconds > 0.01 || TotalItemsCount > 0)
        ? Math.Clamp(100.0 - CourseWatchedPercent, 0.0, 100.0)
        : 0.0;

    public string VideoWatchedTimeText => TimeFormatter.FormatDuration(VideoWatchedSeconds);
    public string VideoRemainingTimeText => TimeFormatter.FormatDuration(VideoRemainingSeconds);
    public string VideoWatchedPercentText => TimeFormatter.FormatPercent(VideoWatchedPercent);
    public string VideoRemainingPercentText => TimeFormatter.FormatPercent(VideoRemainingPercent);

    public string CourseWatchedTimeText => TimeFormatter.FormatCourseDuration(CourseWatchedSeconds);
    public string CourseRemainingTimeText => TimeFormatter.FormatCourseDuration(CourseRemainingSeconds);
    public string CourseWatchedPercentText => TimeFormatter.FormatPercent(CourseWatchedPercent);
    public string CourseRemainingPercentText => TimeFormatter.FormatPercent(CourseRemainingPercent);
}
