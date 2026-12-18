using System.Collections.ObjectModel;
using System.Globalization;
using BRPLAYER.Helpers;
using BRPLAYER.Models;

namespace BRPLAYER.ViewModels;

public sealed class PlaylistViewModel : ObservableObject
{
    private bool _isSelected;
    private bool _isDropTarget;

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
        Items.Clear();
        Model.ReindexItems();
        foreach (var item in Model.Items)
            Items.Add(new MediaItemViewModel(item));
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
    }
}
