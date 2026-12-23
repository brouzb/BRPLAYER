using System.Collections.ObjectModel;
using System.Globalization;
using BRPLAYER.Helpers;
using BRPLAYER.Models;
using BRPLAYER.Services;

namespace BRPLAYER.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private PlaylistViewModel? _selectedPlaylist;
    private MediaItemViewModel? _currentItem;
    private CourseProgress _progress = CourseProgress.Empty;
    private bool _isPlaying;
    private bool _isAudioMode;
    private bool _hasActiveMedia;
    private double _volume = 100.0;
    private double _playbackSpeed = 1.0;
    private AudioBoostMode _boostMode = AudioBoostMode.Auto;
    private bool _subtitlesEnabled = true;
    private string _statusMessage = "Ready";
    private string _memoryStatusText = "Memory Saved";
    private string _memoryDirectory = string.Empty;

    private IReadOnlyList<ChapterInfo> _currentChapters = Array.Empty<ChapterInfo>();
    private IReadOnlyList<SeekMarkerItem> _videoChapterMarkers = Array.Empty<SeekMarkerItem>();
    private IReadOnlyList<SeekMarkerItem> _courseBoundaryMarkers = Array.Empty<SeekMarkerItem>();
    private string _lastCourseMarkerSig = string.Empty;

    public AppMemoryState State { get; private set; } = new();
    public ObservableCollection<PlaylistViewModel> Playlists { get; } = new();

    public PlaylistViewModel? SelectedPlaylist
    {
        get => _selectedPlaylist;
        set
        {
            if (_selectedPlaylist is not null) _selectedPlaylist.IsSelected = false;
            if (SetField(ref _selectedPlaylist, value))
            {
                if (_selectedPlaylist is not null)
                {
                    _selectedPlaylist.IsSelected = true;
                    State.LastActivePlaylistId = _selectedPlaylist.Id;
                    SyncSpeedFromSelectedPlaylist();
                    ResetTemporarySkipBypassOnCourseSwitch();
                    RefreshCurrentVideoSegments();
                }
                else
                {
                    State.LastActivePlaylistId = null;
                    ResetCourseStateWhenDeselected();
                }
                OnPropertyChanged(nameof(ActivePlaylistTitle));
                OnPropertyChanged(nameof(HasPlaylists));
                OnPropertyChanged(nameof(IsMultiFileCourse));
                NotifySidebarHeaderAndTabBadges();
                RecalculateProgress();
            }
        }
    }

    public MediaItemViewModel? CurrentItem
    {
        get => _currentItem;
        set
        {
            if (_currentItem is not null) _currentItem.IsPlaying = false;
            if (SetField(ref _currentItem, value))
            {
                if (_currentItem is not null) _currentItem.IsPlaying = true;
                HasActiveMedia = _currentItem is not null;
                IsAudioMode = _currentItem is not null && _currentItem.IsAudio;
                if (_currentItem is null) SetVideoChapters(Array.Empty<ChapterInfo>());
                RefreshCurrentVideoSegments();
                OnPropertyChanged(nameof(CurrentTitle));
                OnPropertyChanged(nameof(ShowEmptyStage));
                OnPropertyChanged(nameof(CanStopPlayback));
                RecalculateProgress();
            }
        }
    }

    public bool HasPlaylists => Playlists.Count > 0;
    public bool IsMultiFileCourse => SelectedPlaylist is not null && SelectedPlaylist.Items.Count > 1;
    public bool ShowEmptyStage => !HasActiveMedia;
    public string ActivePlaylistTitle => SelectedPlaylist?.Name ?? "No Course Selected";
    public string CurrentTitle => CurrentItem?.Title ?? "Drop a course folder or video to start";

    public bool HasActiveMedia
    {
        get => _hasActiveMedia;
        set
        {
            if (SetField(ref _hasActiveMedia, value))
                OnPropertyChanged(nameof(ShowEmptyStage));
        }
    }

    public bool IsPlaying
    {
        get => _isPlaying;
        set => SetField(ref _isPlaying, value);
    }

    public bool IsAudioMode
    {
        get => _isAudioMode;
        set
        {
            if (SetField(ref _isAudioMode, value))
                NotifyAudioSubtitleOverlayChanged();
        }
    }

    public double Volume
    {
        get => _volume;
        set
        {
            double clamped = Math.Clamp(value, 0.0, 250.0);
            if (SetField(ref _volume, clamped))
            {
                State.Volume = clamped;
                OnPropertyChanged(nameof(VolumeText));
                OnPropertyChanged(nameof(IsMuted));
            }
        }
    }

    public bool IsMuted => Volume <= 0.1;
    public string VolumeText => $"{Math.Round(Volume):0}%";

    public double PlaybackSpeed
    {
        get => _playbackSpeed;
        set
        {
            double normalized = CoursePlaylist.NormalizeSpeed(value);
            if (SetField(ref _playbackSpeed, normalized))
            {
                State.PlaybackSpeed = normalized;
                if (SelectedPlaylist is not null)
                {
                    SelectedPlaylist.Model.PlaybackSpeed = normalized;
                    SelectedPlaylist.RefreshMetrics();
                }
                OnPropertyChanged(nameof(SpeedText));
            }
        }
    }

    public string SpeedText => $"{PlaybackSpeed.ToString("0.0", CultureInfo.InvariantCulture)}x";

    public AudioBoostMode BoostMode
    {
        get => _boostMode;
        set
        {
            if (SetField(ref _boostMode, value))
            {
                State.AutoVolumeBoostEnabled = value != AudioBoostMode.Off;
                OnPropertyChanged(nameof(BoostLabel));
                OnPropertyChanged(nameof(IsBoostActive));
            }
        }
    }

    public string BoostLabel => AudioBoostProfile.GetDisplayName(BoostMode);
    public bool IsBoostActive => BoostMode != AudioBoostMode.Off;

    public bool SubtitlesEnabled
    {
        get => _subtitlesEnabled;
        set
        {
            if (SetField(ref _subtitlesEnabled, value))
                State.SubtitlesEnabled = value;
                NotifyAudioSubtitleOverlayChanged();
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetField(ref _statusMessage, value);
    }

    public string MemoryStatusText
    {
        get => _memoryStatusText;
        set => SetField(ref _memoryStatusText, value);
    }

    public string MemoryDirectory
    {
        get => _memoryDirectory;
        set => SetField(ref _memoryDirectory, value);
    }

    // Video Chapters (Embedded Bookmarks) & Course Boundary Bookmarks
    public IReadOnlyList<ChapterInfo> CurrentChapters => _currentChapters;
    public bool HasVideoChapters => _currentChapters.Count > 0;
    public string ChaptersBadgeText => HasVideoChapters ? $"{_currentChapters.Count}" : "0";

    public IReadOnlyList<SeekMarkerItem> VideoChapterMarkers
    {
        get => _videoChapterMarkers;
        private set => SetField(ref _videoChapterMarkers, value);
    }

    public IReadOnlyList<SeekMarkerItem> CourseBoundaryMarkers
    {
        get => _courseBoundaryMarkers;
        private set => SetField(ref _courseBoundaryMarkers, value);
    }

    public string CurrentChapterDisplay
    {
        get
        {
            if (_currentChapters.Count == 0)
                return string.Empty;

            var active = GetActiveChapter(_progress.VideoWatchedSeconds);
            return active is not null
                ? $"Bookmark {active.Index + 1}/{_currentChapters.Count} · {active.DisplayTitle}"
                : $"Bookmarks ({_currentChapters.Count})";
        }
    }

    // Dual Horizontal Slider Bindings (Video + Total Course)
    public double VideoSliderMax => Math.Max(1.0, _progress.VideoDurationSeconds);
    public double VideoSliderValue => Math.Clamp(_progress.VideoWatchedSeconds, 0.0, VideoSliderMax);
    public string VideoLeftReadout => $"{_progress.VideoWatchedTimeText}  ({_progress.VideoWatchedPercentText})";
    public string VideoRightReadout => $"-{_progress.VideoRemainingTimeText}  ({_progress.VideoRemainingPercentText} left)";

    public double CourseSliderMax => _progress.CourseDurationSeconds > 0.01 ? _progress.CourseDurationSeconds : Math.Max(1.0, _progress.TotalItemsCount);
    public double CourseSliderValue => _progress.CourseDurationSeconds > 0.01
        ? Math.Clamp(ComputeCurrentCourseTimelineSeconds(), 0.0, CourseSliderMax)
        : Math.Clamp(CurrentItem is not null && SelectedPlaylist is not null ? Math.Max(0, SelectedPlaylist.Items.IndexOf(CurrentItem)) : 0.0, 0.0, CourseSliderMax);

    private double ComputeCurrentCourseTimelineSeconds()
    {
        if (SelectedPlaylist is null || SelectedPlaylist.Items.Count == 0)
            return 0.0;

        if (CurrentItem is null)
            return _progress.CourseWatchedSeconds;

        double acc = 0.0;
        foreach (var item in SelectedPlaylist.Items)
        {
            if (item.Id == CurrentItem.Id)
            {
                double dur = Math.Max(0.0, item.Model.DurationSeconds);
                double pos = dur > 0.01 ? Math.Clamp(item.Model.PositionSeconds, 0.0, dur) : Math.Max(0.0, item.Model.PositionSeconds);
                return acc + pos;
            }
            acc += Math.Max(0.0, item.Model.DurationSeconds);
        }
        return _progress.CourseWatchedSeconds;
    }
    public string CourseLeftReadout => $"Course {_progress.CourseWatchedTimeText}  ({_progress.CourseWatchedPercentText})";
    public string CourseRightReadout => $"Left {_progress.CourseRemainingTimeText}  ({_progress.CourseRemainingPercentText})";

    public void SetVideoChapters(IReadOnlyList<ChapterInfo> chapters)
    {
        _currentChapters = chapters ?? Array.Empty<ChapterInfo>();
        VideoChapterMarkers = _currentChapters
            .Select(c => new SeekMarkerItem(c.StartSeconds, c.DisplayTitle, c.TimeText))
            .ToList();

        OnPropertyChanged(nameof(CurrentChapters));
        OnPropertyChanged(nameof(HasVideoChapters));
        OnPropertyChanged(nameof(ChaptersBadgeText));
        OnPropertyChanged(nameof(CurrentChapterDisplay));
    }

    public ChapterInfo? GetActiveChapter(double positionSeconds)
    {
        if (_currentChapters.Count == 0) return null;
        ChapterInfo active = _currentChapters[0];
        for (int i = 0; i < _currentChapters.Count; i++)
        {
            if (_currentChapters[i].StartSeconds <= positionSeconds + 0.5)
                active = _currentChapters[i];
            else
                break;
        }
        return active;
    }

    public ChapterInfo? GetPreviousChapterTarget(double currentPositionSeconds)
    {
        if (_currentChapters.Count == 0) return null;
        var current = GetActiveChapter(currentPositionSeconds) ?? _currentChapters[0];

        // If >3s into the current chapter, jump back to its start; otherwise jump to the previous chapter
        if (currentPositionSeconds - current.StartSeconds > 3.0)
            return current;

        return current.Index > 0 ? _currentChapters[current.Index - 1] : _currentChapters[0];
    }

    public ChapterInfo? GetNextChapterTarget(double currentPositionSeconds)
    {
        if (_currentChapters.Count == 0) return null;
        for (int i = 0; i < _currentChapters.Count; i++)
        {
            if (_currentChapters[i].StartSeconds > currentPositionSeconds + 0.6)
                return _currentChapters[i];
        }
        return null;
    }

    public void LoadFromState(AppMemoryState state, string memoryDir)
    {
        State = state;
        MemoryDirectory = memoryDir;
        Volume = state.Volume;
        SubtitlesEnabled = state.SubtitlesEnabled;
        BoostMode = state.AutoVolumeBoostEnabled ? AudioBoostMode.Auto : AudioBoostMode.Off;

        Playlists.Clear();
        var ordered = state.Playlists
            .OrderByDescending(p => p.IsPinned)
            .ThenBy(p => p.OrderIndex)
            .ToList();
        state.Playlists = ordered;
        foreach (var pl in ordered)
            Playlists.Add(new PlaylistViewModel(pl));

        OnPropertyChanged(nameof(HasPlaylists));
                OnPropertyChanged(nameof(IsMultiFileCourse));

        var last = state.GetLastActivePlaylist();
        SelectedPlaylist = last is not null
            ? Playlists.FirstOrDefault(p => p.Id == last.Id)
            : Playlists.FirstOrDefault();

        if (SelectedPlaylist is null)
            SetPlaybackSpeedSilent(state.PlaybackSpeed);

        RecalculateProgress();
    }

    public void SyncSpeedFromSelectedPlaylist()
    {
        if (SelectedPlaylist is null) return;
        SetPlaybackSpeedSilent(SelectedPlaylist.Model.PlaybackSpeed);
    }

    private void SetPlaybackSpeedSilent(double speed)
    {
        double normalized = CoursePlaylist.NormalizeSpeed(speed);
        if (SetField(ref _playbackSpeed, normalized, nameof(PlaybackSpeed)))
        {
            State.PlaybackSpeed = normalized;
            OnPropertyChanged(nameof(SpeedText));
        }
    }

    public void UpdateLivePlayback(double positionSeconds, double durationSeconds)
    {
        if (CurrentItem is null) return;
        CurrentItem.Model.UpdatePosition(positionSeconds, durationSeconds);
        CurrentItem.RefreshMetrics();
        SelectedPlaylist?.RefreshMetrics();
        RecalculateProgress();
    }

    public void RecalculateProgress()
    {
        _progress = SelectedPlaylist is not null
            ? SelectedPlaylist.Model.CalculateProgress(CurrentItem?.Model)
            : CourseProgress.Empty;

        RebuildCourseBoundaryMarkersIfChanged();

        OnPropertyChanged(nameof(VideoSliderMax));
        OnPropertyChanged(nameof(VideoSliderValue));
        OnPropertyChanged(nameof(VideoLeftReadout));
        OnPropertyChanged(nameof(VideoRightReadout));
        OnPropertyChanged(nameof(CourseSliderMax));
        OnPropertyChanged(nameof(CourseSliderValue));
        OnPropertyChanged(nameof(CourseLeftReadout));
        OnPropertyChanged(nameof(CourseRightReadout));
        OnPropertyChanged(nameof(IsMultiFileCourse));
        OnPropertyChanged(nameof(ActiveCourseCountBadge));
        OnPropertyChanged(nameof(ShowSidebarEmptyEpisodesHint));
        if (_currentChapters.Count > 0)
            OnPropertyChanged(nameof(CurrentChapterDisplay));
    }

    private void RebuildCourseBoundaryMarkersIfChanged()
    {
        if (SelectedPlaylist is null || SelectedPlaylist.Items.Count == 0)
        {
            if (_courseBoundaryMarkers.Count > 0)
            {
                _lastCourseMarkerSig = string.Empty;
                CourseBoundaryMarkers = Array.Empty<SeekMarkerItem>();
            }
            return;
        }

        double totalDur = _progress.CourseDurationSeconds;
        HashCode sigHash = new();
        sigHash.Add(SelectedPlaylist.Id, StringComparer.Ordinal);
        sigHash.Add(SelectedPlaylist.Items.Count);
        sigHash.Add(Math.Round(totalDur, 1));
        foreach (var it in SelectedPlaylist.Items)
        {
            sigHash.Add(it.Id, StringComparer.Ordinal);
            sigHash.Add(Math.Round(Math.Max(0.0, it.Model.DurationSeconds), 1));
            sigHash.Add(it.DisplayIndex);
        }
        string sig = $"{SelectedPlaylist.Id}|{SelectedPlaylist.Items.Count}|{Math.Round(totalDur, 1)}|{sigHash.ToHashCode()}";
        if (sig == _lastCourseMarkerSig) return;
        _lastCourseMarkerSig = sig;

        var markers = new List<SeekMarkerItem>(SelectedPlaylist.Items.Count + 1);
        if (totalDur > 0.01)
        {
            double acc = 0.0;
            foreach (var item in SelectedPlaylist.Items)
            {
                markers.Add(new SeekMarkerItem(
                    Position: acc,
                    Title: $"#{item.DisplayIndex} {item.Title}",
                    TimeText: TimeFormatter.FormatCourseDuration(acc)));
                acc += Math.Max(0.0, item.Model.DurationSeconds);
            }
            // Mark the end of the final episode at the far right edge
            var last = SelectedPlaylist.Items[^1];
            markers.Add(new SeekMarkerItem(
                Position: acc,
                Title: $"End · #{last.DisplayIndex} {last.Title}",
                TimeText: TimeFormatter.FormatCourseDuration(acc),
                IsEndMarker: true));
        }
        else
        {
            // Fallback before ffprobe finishes: mark each episode index start + final end
            for (int i = 0; i < SelectedPlaylist.Items.Count; i++)
            {
                var item = SelectedPlaylist.Items[i];
                markers.Add(new SeekMarkerItem(i, $"#{item.DisplayIndex} {item.Title}", $"Episode {item.DisplayIndex}"));
            }
            markers.Add(new SeekMarkerItem(SelectedPlaylist.Items.Count, "End of Course", "100%", IsEndMarker: true));
        }

        CourseBoundaryMarkers = markers;
    }

    public (MediaItemViewModel? Item, double OffsetSeconds) ResolveCourseSeekTarget(double targetCourseSeconds)
    {
        if (SelectedPlaylist is null || SelectedPlaylist.Items.Count == 0)
            return (null, 0);

        if (_progress.CourseDurationSeconds <= 0.01)
        {
            int idx = Math.Clamp((int)Math.Floor(targetCourseSeconds), 0, SelectedPlaylist.Items.Count - 1);
            return (SelectedPlaylist.Items[idx], 0);
        }

        double acc = 0.0;
        double clamped = Math.Max(0.0, targetCourseSeconds);
        for (int i = 0; i < SelectedPlaylist.Items.Count; i++)
        {
            var itemVm = SelectedPlaylist.Items[i];
            double dur = Math.Max(0.0, itemVm.Model.DurationSeconds);
            bool isLast = i == SelectedPlaylist.Items.Count - 1;

            if (dur > 0.01 && (clamped < acc + dur - 0.01 || isLast))
            {
                double offset = Math.Clamp(clamped - acc, 0.0, Math.Max(0.0, dur - 0.5));
                return (itemVm, offset);
            }
            acc += dur;
        }

        var last = SelectedPlaylist.Items[^1];
        return (last, 0.0);
    }

    public PlaylistViewModel AddOrSelectPlaylist(CoursePlaylist playlist)
    {
        if (!string.IsNullOrEmpty(playlist.SourceFolderPath))
        {
            var existing = Playlists.FirstOrDefault(p =>
                string.Equals(p.SourceFolderPath, playlist.SourceFolderPath, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                SelectedPlaylist = existing;
                return existing;
            }
        }

        State.Playlists.Add(playlist);
        var vm = new PlaylistViewModel(playlist);
        Playlists.Add(vm);
        OnPropertyChanged(nameof(HasPlaylists));
                OnPropertyChanged(nameof(IsMultiFileCourse));
        SelectedPlaylist = vm;
        return vm;
    }

    public void TogglePinPlaylist(PlaylistViewModel plVm)
    {
        int oldIndex = Playlists.IndexOf(plVm);
        if (oldIndex < 0) return;

        bool nowPinned = !plVm.Model.IsPinned;
        plVm.Model.IsPinned = nowPinned;
        plVm.Model.UpdatedUtc = DateTime.UtcNow;

        int pinnedBefore = Playlists.Count(p => p != plVm && p.IsPinned);
        int targetIndex = pinnedBefore;

        if (oldIndex != targetIndex)
            Playlists.Move(oldIndex, targetIndex);

        SyncPlaylistOrderToState();
        plVm.RefreshMetrics();
    }

    public bool ReorderPinnedPlaylist(PlaylistViewModel dragged, PlaylistViewModel target)
    {
        if (ReferenceEquals(dragged, target) || !dragged.IsPinned || !target.IsPinned)
            return false;

        int fromIdx = Playlists.IndexOf(dragged);
        int toIdx = Playlists.IndexOf(target);
        if (fromIdx < 0 || toIdx < 0 || fromIdx == toIdx)
            return false;

        Playlists.Move(fromIdx, toIdx);
        SyncPlaylistOrderToState();
        return true;
    }

    public bool ReorderEpisode(PlaylistViewModel playlist, MediaItemViewModel dragged, MediaItemViewModel target, bool insertAfter)
    {
        if (ReferenceEquals(dragged, target)) return false;

        int fromIdx = playlist.Items.IndexOf(dragged);
        int targetIdx = playlist.Items.IndexOf(target);
        if (fromIdx < 0 || targetIdx < 0) return false;

        int desiredIdx = insertAfter ? targetIdx + 1 : targetIdx;
        if (fromIdx < desiredIdx) desiredIdx--;
        desiredIdx = Math.Clamp(desiredIdx, 0, playlist.Items.Count - 1);
        if (fromIdx == desiredIdx) return false;

        playlist.Items.Move(fromIdx, desiredIdx);

        playlist.Model.Items.Clear();
        foreach (var vm in playlist.Items)
            playlist.Model.Items.Add(vm.Model);

        playlist.Model.HasCustomOrder = true;
        playlist.Model.UpdatedUtc = DateTime.UtcNow;
        playlist.Model.ReindexItems();

        foreach (var vm in playlist.Items)
            vm.RefreshMetrics();

        playlist.RefreshMetrics();

        if (ReferenceEquals(playlist, SelectedPlaylist))
        {
            _lastCourseMarkerSig = string.Empty;
            RecalculateProgress();
            RefreshCurrentVideoSegments();
            NotifySidebarHeaderAndTabBadges();
        }
        return true;
    }

    public void SyncPlaylistOrderToState()
    {
        State.Playlists.Clear();
        for (int i = 0; i < Playlists.Count; i++)
        {
            Playlists[i].Model.OrderIndex = i;
            State.Playlists.Add(Playlists[i].Model);
        }
    }
}







