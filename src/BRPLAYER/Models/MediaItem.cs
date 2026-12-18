using System.Text.Json.Serialization;
using BRPLAYER.Helpers;

namespace BRPLAYER.Models;

public sealed class MediaItem
{
    public List<VideoSegment> Segments { get; set; } = new();
    public List<VideoNote> Notes { get; set; } = new();
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string PlaylistId { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public double DurationSeconds { get; set; }
    public double PositionSeconds { get; set; }
    public bool IsCompleted { get; set; }
    public int OrderIndex { get; set; }
    public DateTime? LastPlayedUtc { get; set; }

    [JsonIgnore]
    public bool IsAudio => MediaFormats.IsAudioOnly(FilePath);

    [JsonIgnore]
    public bool ExistsOnDisk => !string.IsNullOrWhiteSpace(FilePath) && File.Exists(FilePath);

    [JsonIgnore]
    public double EffectiveWatchedSeconds
    {
        get
        {
            if (DurationSeconds <= 0.01) return Math.Max(0.0, PositionSeconds);
            if (IsCompleted) return DurationSeconds;
            return Math.Clamp(PositionSeconds, 0.0, DurationSeconds);
        }
    }

    [JsonIgnore]
    public double WatchedPercent => DurationSeconds > 0.01
        ? Math.Clamp((EffectiveWatchedSeconds / DurationSeconds) * 100.0, 0.0, 100.0)
        : (IsCompleted ? 100.0 : 0.0);

    public void UpdatePosition(double positionSeconds, double durationSeconds, double completionThreshold = 0.97)
    {
        if (durationSeconds > 0.01)
            DurationSeconds = durationSeconds;

        double clamped = Math.Max(0.0, positionSeconds);
        if (DurationSeconds > 0.01)
            clamped = Math.Min(clamped, DurationSeconds);

        PositionSeconds = clamped;
        LastPlayedUtc = DateTime.UtcNow;

        if (DurationSeconds > 5.0 && (PositionSeconds / DurationSeconds) >= completionThreshold)
            IsCompleted = true;
    }
}


