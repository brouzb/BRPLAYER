using System.Text.Json.Serialization;

namespace BRPLAYER.Models;

public sealed class CoursePlaylist
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Untitled Course";
    public string? SourceFolderPath { get; set; }
    public string? LastPlayedItemId { get; set; }
    public double PlaybackSpeed { get; set; } = 1.0;
    public bool AudioNoiseReduction { get; set; }
    public int AudioEqPreset { get; set; }
    public double AudioPitchSemitones { get; set; }
    public bool IsPinned { get; set; }
    public bool HasCustomOrder { get; set; }
    public int OrderIndex { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public List<MediaItem> Items { get; set; } = new();

    public static double NormalizeSpeed(double speed)
    {
        if (double.IsNaN(speed) || double.IsInfinity(speed) || speed <= 0)
            return 1.0;
        return Math.Round(Math.Clamp(speed, 0.2, 3.0), 1, MidpointRounding.AwayFromZero);
    }

    public static int NormalizeAudioEqPreset(int preset) => Math.Clamp(preset, 0, 2);

    public static double NormalizePitchSemitones(double semitones)
    {
        if (double.IsNaN(semitones) || double.IsInfinity(semitones))
            return 0.0;
        double clamped = Math.Clamp(semitones, -4.0, 4.0);
        return Math.Round(clamped * 2.0, MidpointRounding.AwayFromZero) / 2.0;
    }

    [JsonIgnore]
    public MediaItem? ResumeItem
    {
        get
        {
            if (Items.Count == 0) return null;
            if (!string.IsNullOrEmpty(LastPlayedItemId))
            {
                var found = Items.FirstOrDefault(i => i.Id == LastPlayedItemId);
                if (found is not null) return found;
            }
            return Items.FirstOrDefault(i => !i.IsCompleted) ?? Items[0];
        }
    }

    public CourseProgress CalculateProgress(MediaItem? activeItem = null)
    {
        var current = activeItem ?? ResumeItem;
        double videoWatched = current?.EffectiveWatchedSeconds ?? 0.0;
        double videoDuration = current?.DurationSeconds ?? 0.0;

        double courseWatched = 0.0;
        double courseDuration = 0.0;
        int completedCount = 0;

        foreach (var item in Items)
        {
            if (item.IsCompleted) completedCount++;
            double dur = Math.Max(0.0, item.DurationSeconds);
            courseDuration += dur;
            courseWatched += item.EffectiveWatchedSeconds;
        }

        return new CourseProgress(
            VideoWatchedSeconds: videoWatched,
            VideoDurationSeconds: videoDuration,
            CourseWatchedSeconds: Math.Min(courseWatched, courseDuration > 0 ? courseDuration : courseWatched),
            CourseDurationSeconds: courseDuration,
            CompletedItemsCount: completedCount,
            TotalItemsCount: Items.Count);
    }

    public void ReindexItems()
    {
        for (int i = 0; i < Items.Count; i++)
        {
            Items[i].OrderIndex = i;
            Items[i].PlaylistId = Id;
        }
    }
}

