using BRPLAYER.Helpers;
using BRPLAYER.Models;

namespace BRPLAYER.ViewModels;

public sealed class MediaItemViewModel : ObservableObject
{
    private bool _isPlaying;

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

    public void RefreshMetrics()
    {
        OnPropertyChanged(nameof(IsCompleted));
        OnPropertyChanged(nameof(WatchedPercent));
        OnPropertyChanged(nameof(DisplayIndex));
        OnPropertyChanged(nameof(MetaLine));
    }
}
