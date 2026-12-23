using BRPLAYER.Helpers;
using BRPLAYER.Models;

namespace BRPLAYER.ViewModels;

public sealed class MediaItemViewModel : ObservableObject
{
    private bool _isPlaying;
    private bool _isDropTargetBefore;
    private bool _isDropTargetAfter;
    private bool _hasTranscript;
    private bool _isTranscribing;
    private double _transcriptPercent;

    public MediaItem Model { get; }

    public MediaItemViewModel(MediaItem model)
    {
        Model = model;
    }

    public string Id => Model.Id;
    public string Title => Model.Title;
    public string FilePath => Model.FilePath;
    public bool IsAudio => Model.IsAudio;
    public bool IsCompleted => Model.IsCompleted;
    public double WatchedPercent => Model.WatchedPercent;
    public int DisplayIndex => Model.OrderIndex + 1;

    public string MetaLine
    {
        get
        {
            string dur = Model.DurationSeconds > 0.01 ? TimeFormatter.FormatDuration(Model.DurationSeconds) : "--:--";
            if (Model.IsCompleted) return $"{dur} · Completed";
            if (Model.PositionSeconds > 1.0)
                return $"{TimeFormatter.FormatDuration(Model.PositionSeconds)} / {dur} · {TimeFormatter.FormatPercent(Model.WatchedPercent)}";
            return dur;
        }
    }

    public bool IsPlaying
    {
        get => _isPlaying;
        set => SetField(ref _isPlaying, value);
    }

    public bool IsDropTargetBefore
    {
        get => _isDropTargetBefore;
        set => SetField(ref _isDropTargetBefore, value);
    }

    public bool IsDropTargetAfter
    {
        get => _isDropTargetAfter;
        set => SetField(ref _isDropTargetAfter, value);
    }

    public bool HasTranscript
    {
        get => _hasTranscript;
        private set
        {
            if (SetField(ref _hasTranscript, value))
                OnPropertyChanged(nameof(CopyTextToolTip));
        }
    }

    public bool IsTranscribing
    {
        get => _isTranscribing;
        private set
        {
            if (SetField(ref _isTranscribing, value))
            {
                OnPropertyChanged(nameof(TranscriptProgressText));
                OnPropertyChanged(nameof(CopyTextToolTip));
            }
        }
    }

    public double TranscriptPercent
    {
        get => _transcriptPercent;
        private set
        {
            double clamped = Math.Clamp(value, 0.0, 100.0);
            if (SetField(ref _transcriptPercent, clamped))
                OnPropertyChanged(nameof(TranscriptProgressText));
        }
    }

    public string TranscriptProgressText => _isTranscribing ? $"{Math.Round(_transcriptPercent):0}%" : string.Empty;

    public string CopyTextToolTip =>
        _isTranscribing
            ? $"Transcribing ({Math.Round(_transcriptPercent):0}%) · Click to stop"
            : _hasTranscript
                ? "Copy clean text for AI (no timestamps) · Right-click to re-transcribe"
                : "Transcribe & copy clean text for AI (choose FA / EN)";

    public void SetTranscriptState(bool hasTranscript, bool isTranscribing, double percent = 0.0)
    {
        HasTranscript = hasTranscript;
        IsTranscribing = isTranscribing;
        TranscriptPercent = isTranscribing ? percent : (hasTranscript ? 100.0 : 0.0);
    }

    public void RefreshMetrics()
    {
        OnPropertyChanged(nameof(IsCompleted));
        OnPropertyChanged(nameof(WatchedPercent));
        OnPropertyChanged(nameof(DisplayIndex));
        OnPropertyChanged(nameof(MetaLine));
    }
}
