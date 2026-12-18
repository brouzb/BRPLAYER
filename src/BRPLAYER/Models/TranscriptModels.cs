using System.Text.Json.Serialization;
using System.Windows;
using BRPLAYER.Helpers;
using BRPLAYER.ViewModels;

namespace BRPLAYER.Models;

public sealed record TranscriptWord(string Text, double Start, double End, bool Join = false);

public sealed class TranscriptCue : ObservableObject
{
    private bool _isActive;

    public int Index { get; set; }
    public double StartSeconds { get; set; }
    public double EndSeconds { get; set; }
    public string Text { get; set; } = string.Empty;
    public bool IsRtl { get; set; }

    [JsonIgnore] public string TimeText => TimeFormatter.FormatDuration(StartSeconds);
    [JsonIgnore] public FlowDirection TextFlowDirection => IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    [JsonIgnore] public HorizontalAlignment TextHorizontalAlignment => IsRtl ? HorizontalAlignment.Right : HorizontalAlignment.Left;

    [JsonIgnore]
    public bool IsActive
    {
        get => _isActive;
        set => SetField(ref _isActive, value);
    }
}

public sealed class VideoTranscriptData
{
    public int SchemaVersion { get; set; } = 1;
    public string MediaFileName { get; set; } = string.Empty;
    public string MediaTitle { get; set; } = string.Empty;
    public string Language { get; set; } = "fa";
    public long FileSizeBytes { get; set; }
    public bool IsComplete { get; set; }
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public List<TranscriptCue> Cues { get; set; } = new();
}

public sealed class TranscriptPreferences
{
    public bool AutoTranscribeEnabled { get; set; }
    public Dictionary<string, string> CourseLanguages { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed record TranscriptLiveUpdate(
    string MediaFilePath,
    string Language,
    string SrtPath,
    IReadOnlyList<TranscriptCue> Cues,
    double ProgressPercent,
    bool IsComplete,
    int BatchIndex,
    int BatchTotal,
    string StageText);
