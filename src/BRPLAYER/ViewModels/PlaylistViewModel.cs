using System.Collections.ObjectModel;
using System.Globalization;
using BRPLAYER.Helpers;
using BRPLAYER.Models;

namespace BRPLAYER.ViewModels;

public sealed class PlaylistViewModel : ObservableObject
{
    private bool _isSelected;
    private bool _isDropTarget;
    private int _transcribedCount;
    private bool _isCourseTranscribing;
    private double _courseTranscriptPercent;

    public CoursePlaylist Model { get; }
    public ObservableCollection<MediaItemViewModel> Items { get; } = new();

    public PlaylistViewModel(CoursePlaylist model)
    {
        Model = model;
        SyncItemsFromModel();
    }

    public string Id => Model.Id;
    public string Name => Model.Name;
    public string? SourceFolderPath => Model.SourceFolderPath;
    public bool IsPinned => Model.IsPinned;
    public string PinToolTip => IsPinned ? "Unpin course (drag pinned cards to reorder)" : "Pin course to top";

    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    public bool IsDropTarget
    {
        get => _isDropTarget;
        set => SetField(ref _isDropTarget, value);
    }

    public int TranscribedCount
    {
        get => _transcribedCount;
        private set
        {
            if (SetField(ref _transcribedCount, value))
            {
                OnPropertyChanged(nameof(HasAnyTranscript));
                OnPropertyChanged(nameof(IsAllTranscribed));
                OnPropertyChanged(nameof(CourseCopyTextToolTip));
            }
        }
    }

    public bool HasAnyTranscript => _transcribedCount > 0;
    public bool IsAllTranscribed => Items.Count > 0 && _transcribedCount >= Items.Count;

    public bool IsCourseTranscribing
    {
        get => _isCourseTranscribing;
        private set
        {
            if (SetField(ref _isCourseTranscribing, value))
            {
                OnPropertyChanged(nameof(CourseTranscriptProgressText));
                OnPropertyChanged(nameof(CourseCopyTextToolTip));
            }
        }
    }

    public double CourseTranscriptPercent
    {
        get => _courseTranscriptPercent;
        private set
        {
            double clamped = Math.Clamp(value, 0.0, 100.0);
            if (SetField(ref _courseTranscriptPercent, clamped))
                OnPropertyChanged(nameof(CourseTranscriptProgressText));
        }
    }

    public string CourseTranscriptProgressText =>
        _isCourseTranscribing ? $"{Math.Round(_courseTranscriptPercent):0}%" : string.Empty;

    public string CourseCopyTextToolTip =>
        _isCourseTranscribing
            ? $"Generating course subtitles ({Math.Round(_courseTranscriptPercent):0}%) · Click to stop"
            : IsAllTranscribed
                ? $"Subtitles ready ({_transcribedCount}/{Items.Count}) · Click to copy full course text for AI"
                : _transcribedCount > 0
                    ? $"Subtitles partially ready ({_transcribedCount}/{Items.Count}) · Click to generate rest · Right-click to copy ready"
                    : "Generate offline live subtitles & text for this course (Right-click to choose language)";

    public void SetCourseTranscriptState(int transcribedCount, bool isTranscribing, double percent = 0.0)
    {
        TranscribedCount = transcribedCount;
        IsCourseTranscribing = isTranscribing;
        CourseTranscriptPercent = isTranscribing ? percent : (IsAllTranscribed ? 100.0 : 0.0);
    }

    public double CoursePercent => Model.CalculateProgress().CourseWatchedPercent;
    public string PercentBadge => TimeFormatter.FormatPercent(CoursePercent);

    public string SummaryLine
    {
        get
        {
            var p = Model.CalculateProgress();
            string rem = p.CourseDurationSeconds > 0.01 ? $"{p.CourseRemainingTimeText} left" : "Scanning...";
            double spd = CoursePlaylist.NormalizeSpeed(Model.PlaybackSpeed);
            string spdTag = Math.Abs(spd - 1.0) >= 0.05
                ? $" · {spd.ToString("0.0", CultureInfo.InvariantCulture)}x"
                : string.Empty;
            return $"{p.CompletedItemsCount}/{p.TotalItemsCount} lessons{spdTag} · {rem}";
        }
    }

    public string ResumeLabel
    {
        get
        {
            var resume = Model.ResumeItem;
            if (resume is null) return "Empty folder";
            return resume.PositionSeconds > 1.0
                ? $"Resume: {resume.Title} ({TimeFormatter.FormatDuration(resume.PositionSeconds)})"
                : $"Next: {resume.Title}";
        }
    }

    public void SyncItemsFromModel()
    {
        var existingById = new Dictionary<string, MediaItemViewModel>(Items.Count, StringComparer.Ordinal);
        foreach (var existing in Items)
            existingById[existing.Id] = existing;

        Model.ReindexItems();
        Items.Clear();
        foreach (var item in Model.Items)
        {
            if (existingById.TryGetValue(item.Id, out var reused) && ReferenceEquals(reused.Model, item))
            {
                reused.RefreshMetrics();
                Items.Add(reused);
            }
            else
            {
                Items.Add(new MediaItemViewModel(item));
            }
        }
        RefreshMetrics();
    }

    public void RefreshMetrics()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(IsPinned));
        OnPropertyChanged(nameof(PinToolTip));
        OnPropertyChanged(nameof(CoursePercent));
        OnPropertyChanged(nameof(PercentBadge));
        OnPropertyChanged(nameof(SummaryLine));
        OnPropertyChanged(nameof(ResumeLabel));
        OnPropertyChanged(nameof(IsAllTranscribed));
        OnPropertyChanged(nameof(CourseCopyTextToolTip));
    }
}

