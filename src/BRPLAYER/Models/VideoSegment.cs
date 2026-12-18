using System.Text.Json.Serialization;

namespace BRPLAYER.Models;

public enum VideoSegmentKind
{
    Highlight = 1,
    Skip = 2
}

public enum SegmentPlaybackMode
{
    ApplySkips = 0,
    IgnoreSkips = 1,
    HighlightsOnly = 2
}

public sealed class VideoSegment
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public VideoSegmentKind Kind { get; set; } = VideoSegmentKind.Highlight;
    public double StartSeconds { get; set; }
    public double EndSeconds { get; set; }

    [JsonIgnore]
    public double DurationSeconds => Math.Max(0.0, EndSeconds - StartSeconds);

    public VideoSegment Clone() => new()
    {
        Id = Id,
        Kind = Kind,
        StartSeconds = StartSeconds,
        EndSeconds = EndSeconds
    };
}

public sealed record SegmentPlaybackDecision(
    bool ShouldJump,
    double TargetSeconds,
    bool ReachedEndOfHighlights,
    string? Reason = null)
{
    public static SegmentPlaybackDecision Continue { get; } = new(false, 0, false);
}

public sealed record CourseHighlightReelItem(
    string MediaItemId,
    int EpisodeNumber,
    string EpisodeTitle,
    string SegmentId,
    double StartSeconds,
    double EndSeconds,
    double MediaDurationSeconds,
    double ReelStartSeconds,
    double ReelEndSeconds)
{
    public double DurationSeconds => Math.Max(0.0, EndSeconds - StartSeconds);
}

public sealed record CourseTimelineSegment(
    string MediaItemId,
    int EpisodeNumber,
    string EpisodeTitle,
    string SegmentId,
    VideoSegmentKind Kind,
    double CourseStartSeconds,
    double CourseEndSeconds,
    double LocalStartSeconds,
    double LocalEndSeconds);

public sealed record CourseTimelineNote(
    string MediaItemId,
    int EpisodeNumber,
    string EpisodeTitle,
    double CourseTimestampSeconds,
    VideoNote Note);
