using System.Globalization;
using BRPLAYER.Helpers;
using BRPLAYER.Models;
using BRPLAYER.Services;

namespace BRPLAYER.ViewModels;

public sealed partial class MainViewModel
{
    private SegmentPlaybackMode _segmentMode = SegmentPlaybackMode.ApplySkips;
    private IReadOnlyList<VideoSegment> _currentVideoSegments = Array.Empty<VideoSegment>();
    private IReadOnlyList<VideoNote> _currentVideoNotes = Array.Empty<VideoNote>();
    private IReadOnlyList<CourseHighlightReelItem> _courseHighlightReelItems = Array.Empty<CourseHighlightReelItem>();
    private IReadOnlyList<CourseTimelineSegment> _courseTimelineSegments = Array.Empty<CourseTimelineSegment>();
    private IReadOnlyList<CourseTimelineNote> _courseTimelineNotes = Array.Empty<CourseTimelineNote>();
    private VideoSegment? _livePaintPreviewSegment;
    private bool _isLivePreviewErase;
    private VideoSegmentKind? _activeMouseMarkKind;
    private CourseHighlightStats _courseHighlightStats = new(0, 0, 0, 0, 0, false);
    private double _courseReelTotalSeconds;
    private double _courseReelCurrentPosition = -1.0;
    private bool _isNotesTabSelected;
    private string _undoSegmentBannerText = string.Empty;

    public SegmentPlaybackMode SegmentMode
    {
        get => _segmentMode;
        set
        {
            if (SetField(ref _segmentMode, value))
                RaiseSegmentModeProperties();
        }
    }

    public IReadOnlyList<VideoSegment> CurrentVideoSegments
    {
        get => _currentVideoSegments;
        private set => SetField(ref _currentVideoSegments, value);
    }

    public IReadOnlyList<VideoNote> CurrentVideoNotes
    {
        get => _currentVideoNotes;
        private set => SetField(ref _currentVideoNotes, value);
    }

    public IReadOnlyList<CourseTimelineSegment> CourseTimelineSegments
    {
        get => _courseTimelineSegments;
        private set => SetField(ref _courseTimelineSegments, value);
    }

    public IReadOnlyList<CourseTimelineNote> CourseTimelineNotes
    {
        get => _courseTimelineNotes;
        private set => SetField(ref _courseTimelineNotes, value);
    }

    public IReadOnlyList<CourseHighlightReelItem> CourseHighlightReelItems
    {
        get => _courseHighlightReelItems;
        private set => SetField(ref _courseHighlightReelItems, value);
    }

    public double CourseReelTotalSeconds
    {
        get => _courseReelTotalSeconds;
        private set => SetField(ref _courseReelTotalSeconds, value);
    }

    public double CourseReelCurrentPosition
    {
        get => _courseReelCurrentPosition;
        private set
        {
            if (Math.Abs(_courseReelCurrentPosition - value) > 0.04)
            {
                _courseReelCurrentPosition = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CourseReelReadout));
            }
        }
    }

    public string CourseReelReadout
    {
        get
        {
            string totalTxt = TimeFormatter.FormatDuration(_courseReelTotalSeconds);
            if (_courseReelCurrentPosition >= 0.0)
                return $"{TimeFormatter.FormatDuration(_courseReelCurrentPosition)} / {totalTxt}";
            return $"{totalTxt} ({CourseHighlightCount})";
        }
    }

    public VideoSegment? LivePaintPreviewSegment
    {
        get => _livePaintPreviewSegment;
        set => SetField(ref _livePaintPreviewSegment, value);
    }

    public bool IsLivePreviewErase
    {
        get => _isLivePreviewErase;
        set => SetField(ref _isLivePreviewErase, value);
    }

    public VideoSegmentKind? ActiveMouseMarkKind
    {
        get => _activeMouseMarkKind;
        set
        {
            if (SetField(ref _activeMouseMarkKind, value))
            {
                OnPropertyChanged(nameof(IsMarkingHighlight));
                OnPropertyChanged(nameof(IsMarkingSkip));
                OnPropertyChanged(nameof(MarkHighlightLabel));
                OnPropertyChanged(nameof(MarkSkipLabel));
            }
        }
    }

    public bool IsMarkingHighlight => _activeMouseMarkKind == VideoSegmentKind.Highlight;
    public bool IsMarkingSkip => _activeMouseMarkKind == VideoSegmentKind.Skip;
    public string MarkHighlightLabel => IsMarkingHighlight ? "Stop Highlight" : "Highlight";
    public string MarkSkipLabel => IsMarkingSkip ? "Stop Skip" : "Skip";

    public int HighlightCount => _currentVideoSegments.Count(s => s.Kind == VideoSegmentKind.Highlight);
    public int SkipCount => _currentVideoSegments.Count(s => s.Kind == VideoSegmentKind.Skip);
    public int NoteCount => _currentVideoNotes.Count;
    public bool HasSkips => SkipCount > 0;
    public bool HasHighlights => HighlightCount > 0;
    public bool HasNotes => NoteCount > 0;

    public CourseHighlightStats CourseHighlights => _courseHighlightStats;
    public int CourseHighlightCount => _courseHighlightStats.TotalHighlightClips;
    public int CourseHighlightedFileCount => _courseHighlightStats.HighlightedFileCount;
    public bool HasCourseHighlights => CourseHighlightCount > 0;
    public string CourseHighlightDurationText =>
        _courseHighlightStats.TotalHighlightSeconds > 0.5
            ? TimeFormatter.FormatCourseDuration(_courseHighlightStats.TotalHighlightSeconds)
            : "0s";

    public bool IsSkipsApplied => SegmentMode == SegmentPlaybackMode.ApplySkips;
    public bool IsSkipsIgnored => SegmentMode == SegmentPlaybackMode.IgnoreSkips;
    public bool IsHighlightsOnly => SegmentMode == SegmentPlaybackMode.HighlightsOnly;
    public bool IsFullCourseMode => !IsHighlightsOnly;
    public string PlayHlButtonLabel => IsHighlightsOnly ? "Playing HL" : "Play HL";
    public string CompactHlSwitchLabel
    {
        get
        {
            int count = IsMultiFileCourse ? CourseHighlightCount : HighlightCount;
            return count > 0 ? $"HL ({count})" : "HL";
        }
    }

    public string SkipsToggleLabel =>
        SegmentMode == SegmentPlaybackMode.IgnoreSkips
            ? (SkipCount > 0 ? $"Skips: OFF (Temp · {SkipCount})" : "Skips: OFF (Temp)")
            : (SkipCount > 0 ? $"Skips: ON ({SkipCount})" : "Skips: ON");

    public string HighlightsToggleLabel
    {
        get
        {
            int count = IsMultiFileCourse ? CourseHighlightCount : HighlightCount;
            string prefix = IsMultiFileCourse ? "Course HL" : "HL Only";
            if (SegmentMode == SegmentPlaybackMode.HighlightsOnly)
                return count > 0 ? $"{prefix}: ON ({count})" : $"{prefix}: ON";

            return count > 0 ? $"{prefix} ({count})" : prefix;
        }
    }

    public string NotesBadgeLabel => NoteCount > 0 ? $"Note ({NoteCount})" : "+ Note";
    public string NotesTabLabel => NoteCount > 0 ? $"Notes ({NoteCount})" : "Notes";
    public bool ShowEmptyNotesHint => NoteCount == 0;

    public bool IsNotesTabSelected
    {
        get => _isNotesTabSelected;
        set
        {
            if (SetField(ref _isNotesTabSelected, value))
                OnPropertyChanged(nameof(IsEpisodesTabSelected));
        }
    }

    public bool IsEpisodesTabSelected => !IsNotesTabSelected && !IsTranscriptTabSelected;

    public string UndoSegmentBannerText
    {
        get => _undoSegmentBannerText;
        set
        {
            if (SetField(ref _undoSegmentBannerText, value))
                OnPropertyChanged(nameof(HasUndoSegment));
        }
    }

    public bool HasUndoSegment => !string.IsNullOrWhiteSpace(_undoSegmentBannerText);

    public bool IsSpeedModified => Math.Abs(PlaybackSpeed - 1.0) > 0.01;
    public string CompactSpeedText => PlaybackSpeed.ToString("0.0", CultureInfo.InvariantCulture) + "x";

    public void NotifyMediaPillStates()
    {
        OnPropertyChanged(nameof(IsBoostActive));
        OnPropertyChanged(nameof(IsSpeedModified));
        OnPropertyChanged(nameof(CompactSpeedText));
    }

    public void ResetTemporarySkipBypassOnCourseSwitch()
    {
        if (SegmentMode == SegmentPlaybackMode.IgnoreSkips)
            SegmentMode = SegmentPlaybackMode.ApplySkips;
    }

    public void UpdateCourseReelPlayhead(string? activeItemId, double posSeconds)
    {
        CourseReelCurrentPosition = SegmentTimelineService.MapToCourseReelPosition(
            _courseHighlightReelItems, activeItemId, posSeconds);
    }

    public void RefreshCurrentVideoSegments()
    {
        if (CurrentItem?.Model.Segments is { Count: > 0 } segs)
            CurrentVideoSegments = segs.Select(s => s.Clone()).ToList();
        else
            CurrentVideoSegments = Array.Empty<VideoSegment>();

        if (CurrentItem?.Model.Notes is { Count: > 0 } notes)
            CurrentVideoNotes = notes.Select(n => n.Clone()).OrderBy(n => n.TimestampSeconds).ToList();
        else
            CurrentVideoNotes = Array.Empty<VideoNote>();

        _courseHighlightStats = SegmentTimelineService.GetCourseHighlightStats(SelectedPlaylist?.Model);
        var reel = SegmentTimelineService.BuildCourseHighlightReel(SelectedPlaylist?.Model);
        CourseHighlightReelItems = reel;
        var (cSegs, cNotes) = SegmentTimelineService.BuildCourseTimelineAnnotations(SelectedPlaylist?.Model);
        CourseTimelineSegments = cSegs;
        CourseTimelineNotes = cNotes;
        CourseReelTotalSeconds = reel.Count > 0 ? reel[^1].ReelEndSeconds : 0.0;
        UpdateCourseReelPlayhead(CurrentItem?.Id, CurrentItem?.Model.PositionSeconds ?? 0.0);

        RaiseSegmentModeProperties();
    }

    private void RaiseSegmentModeProperties()
    {
        OnPropertyChanged(nameof(HighlightCount));
        OnPropertyChanged(nameof(SkipCount));
        OnPropertyChanged(nameof(NoteCount));
        OnPropertyChanged(nameof(HasSkips));
        OnPropertyChanged(nameof(HasHighlights));
        OnPropertyChanged(nameof(HasNotes));
        OnPropertyChanged(nameof(CourseHighlights));
        OnPropertyChanged(nameof(CourseHighlightCount));
        OnPropertyChanged(nameof(CourseHighlightedFileCount));
        OnPropertyChanged(nameof(HasCourseHighlights));
        OnPropertyChanged(nameof(CourseHighlightDurationText));
        OnPropertyChanged(nameof(CourseReelReadout));
        OnPropertyChanged(nameof(IsSkipsApplied));
        OnPropertyChanged(nameof(IsSkipsIgnored));
        OnPropertyChanged(nameof(IsHighlightsOnly));
        OnPropertyChanged(nameof(IsFullCourseMode));
        OnPropertyChanged(nameof(PlayHlButtonLabel));
        OnPropertyChanged(nameof(CompactHlSwitchLabel));
        OnPropertyChanged(nameof(SkipsToggleLabel));
        OnPropertyChanged(nameof(HighlightsToggleLabel));
        OnPropertyChanged(nameof(NotesBadgeLabel));
        OnPropertyChanged(nameof(NotesTabLabel));
        OnPropertyChanged(nameof(HasSidebarNotesCount));
        OnPropertyChanged(nameof(SidebarNotesCountText));
        OnPropertyChanged(nameof(ShowEmptyNotesHint));
    }
}





