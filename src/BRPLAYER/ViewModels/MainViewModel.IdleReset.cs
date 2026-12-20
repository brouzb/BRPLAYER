using BRPLAYER.Models;
using BRPLAYER.Services;

namespace BRPLAYER.ViewModels;

public sealed partial class MainViewModel
{
    public bool CanStopPlayback => HasActiveMedia || SelectedPlaylist is not null;
    public bool HasSelectedPlaylist => SelectedPlaylist is not null;

    public string ActiveCourseCountBadge => SelectedPlaylist is { Items.Count: > 0 } pl
        ? (pl.Items.Count == 1 ? "1 lesson" : $"{pl.Items.Count} lessons")
        : string.Empty;

    public bool ShowSidebarEmptyEpisodesHint => SelectedPlaylist is null || SelectedPlaylist.Items.Count == 0;

    public string SidebarEmptyEpisodesHintText => HasPlaylists
        ? "No course active.\nClick any course above to resume."
        : "No courses yet.\nDrag & drop a folder or click '+ Add' above.";

    public bool HasSidebarNotesCount => CurrentVideoNotes.Count > 0;
    public string SidebarNotesCountText => CurrentVideoNotes.Count.ToString();

    public bool HasSidebarTranscriptCount => _allTranscriptCues.Count > 0;
    public string SidebarTranscriptCountText => _allTranscriptCues.Count.ToString();

    public void NotifySidebarHeaderAndTabBadges()
    {
        OnPropertyChanged(nameof(CanStopPlayback));
        OnPropertyChanged(nameof(HasSelectedPlaylist));
        OnPropertyChanged(nameof(ActiveCourseCountBadge));
        OnPropertyChanged(nameof(ShowSidebarEmptyEpisodesHint));
        OnPropertyChanged(nameof(SidebarEmptyEpisodesHintText));
        OnPropertyChanged(nameof(HasSidebarNotesCount));
        OnPropertyChanged(nameof(SidebarNotesCountText));
        OnPropertyChanged(nameof(HasSidebarTranscriptCount));
        OnPropertyChanged(nameof(SidebarTranscriptCountText));
        OnPropertyChanged(nameof(HasPlaylists));
    }

    public void ResetCourseStateWhenDeselected()
    {
        _activeMouseMarkKind = null;
        _livePaintPreviewSegment = null;
        _isLivePreviewErase = false;
        _undoSegmentBannerText = string.Empty;
        _courseHighlightStats = new CourseHighlightStats(0, 0, 0, 0, 0, false);

        CurrentVideoSegments = Array.Empty<VideoSegment>();
        CurrentVideoNotes = Array.Empty<VideoNote>();
        CourseTimelineSegments = Array.Empty<CourseTimelineSegment>();
        CourseTimelineNotes = Array.Empty<CourseTimelineNote>();
        CourseHighlightReelItems = Array.Empty<CourseHighlightReelItem>();
        CourseReelTotalSeconds = 0;
        CourseReelCurrentPosition = -1.0;

        SegmentMode = SegmentPlaybackMode.ApplySkips;
        SetVideoChapters(Array.Empty<ChapterInfo>());

        SetTranscriptCues(Array.Empty<TranscriptCue>());
        TranscriptSearchQuery = string.Empty;
        TranscriptProgressPercent = 0;
        IsTranscribing = false;
        TranscriptStatusText = "Select a course to transcribe offline";
        ShowSmartAutoSubPrompt = false;
        ResetAudioEnhancerDisplayToIdle();
        NotifyAudioSubtitleOverlayChanged();

        OnPropertyChanged(string.Empty);
    }

    public void ResetAllCourseAndMediaStateToIdle(bool deselectPlaylist = true)
    {
        if (_currentItem is not null)
        {
            _currentItem.IsPlaying = false;
            _currentItem = null;
        }
        HasActiveMedia = false;
        IsAudioMode = false;
        IsPlaying = false;

        if (deselectPlaylist)
        {
            if (_selectedPlaylist is not null)
            {
                _selectedPlaylist.IsSelected = false;
                _selectedPlaylist = null;
            }
            State.LastActivePlaylistId = null;
        }

        ResetCourseStateWhenDeselected();
        RecalculateProgress();
        OnPropertyChanged(string.Empty);
    }
}


