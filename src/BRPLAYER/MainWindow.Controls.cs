using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using BRPLAYER.Controls;
using BRPLAYER.Helpers;
using BRPLAYER.Models;
using BRPLAYER.Services;
using Microsoft.Win32;

namespace BRPLAYER;

public partial class MainWindow
{
    private double _pendingVideoSeek;
    private double _pendingCourseSeek;
    private double _videoMouseDownX;
    private double _courseMouseDownX;
    private SeekMarkerItem? _videoDownMarker;
    private SeekMarkerItem? _courseDownMarker;

    private static double ComputeSliderValueFromMouse(Slider slider, MouseEventArgs e)
    {
        const double thumbHalf = 7.0;
        double width = slider.ActualWidth;
        double usable = Math.Max(1.0, width - (thumbHalf * 2.0));
        double x = e.GetPosition(slider).X;
        double ratio = Math.Clamp((x - thumbHalf) / usable, 0.0, 1.0);
        return slider.Minimum + ratio * (slider.Maximum - slider.Minimum);
    }

    private static bool ContainsRtlChars(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (char ch in text)
        {
            if (ch is >= '\u0600' and <= '\u06FF' or >= '\u0750' and <= '\u077F' or >= '\uFB50' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFF')
                return true;
        }
        return false;
    }

    private void ShowNoteHoverPreview(VideoNote note, double anchorX)
    {
        string firstLine = note.FirstLine;
        NoteHoverTimeText.Text = note.TimeText;
        NoteHoverLineText.Text = firstLine;
        NoteHoverLineText.FlowDirection = ContainsRtlChars(firstLine)
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;

        double hostWidth = Math.Max(200.0, VideoSeekHost.ActualWidth);
        double approxWidth = Math.Min(360.0, 78.0 + firstLine.Length * 7.2);
        NoteHoverPopup.HorizontalOffset = Math.Clamp(anchorX - (approxWidth * 0.5), 4.0, Math.Max(4.0, hostWidth - approxWidth - 4.0));
        NoteHoverPopup.VerticalOffset = -34.0;
        if (!NoteHoverPopup.IsOpen)
            NoteHoverPopup.IsOpen = true;
    }

    private void HideNoteHoverPreview()
    {
        if (NoteHoverPopup.IsOpen)
            NoteHoverPopup.IsOpen = false;
    }

    // --------------------------------------------------------------------------
    // Video Seekbar + Comment Speech-Bubble Icons (Click Opens Note WITHOUT Jumping!)
    // --------------------------------------------------------------------------
    private void VideoSeekHost_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_vm.CurrentItem is null) return;

        Point pt = e.GetPosition(VideoSeekHost);
        var noteHit = VideoNotesOverlay.HitTestNote(pt);

        if (noteHit.Note is not null && pt.Y <= 23.0)
        {
            HideNoteHoverPreview();
            OpenEditNoteWithoutPausing(noteHit.Note);
            e.Handled = true;
            return;
        }

        if (pt.Y < 18.0)
        {
            e.Handled = true;
            return;
        }

        HideNoteHoverPreview();
        double mouseX = e.GetPosition(VideoSlider).X;
        _videoMouseDownX = mouseX;
        _videoDownMarker = VideoChapterMarkers.HitTestMarker(mouseX, hitRadius: 7.0);

        double target = _videoDownMarker?.Position ?? ComputeSliderValueFromMouse(VideoSlider, e);
        _isDraggingVideoSlider = true;
        _pendingVideoSeek = target;
        VideoSlider.SetCurrentValue(RangeBase.ValueProperty, target);
        VideoSeekHost.CaptureMouse();
        e.Handled = true;
    }

    private void VideoSeekHost_MouseMove(object sender, MouseEventArgs e)
    {
        Point pt = e.GetPosition(VideoSeekHost);

        if (_isDraggingVideoSlider && e.LeftButton == MouseButtonState.Pressed)
        {
            HideNoteHoverPreview();
            double mouseX = e.GetPosition(VideoSlider).X;
            var hoveredChapter = VideoChapterMarkers.UpdateHover(mouseX, hitRadius: 7.0);
            double target = ComputeSliderValueFromMouse(VideoSlider, e);
            _pendingVideoSeek = target;
            VideoSlider.SetCurrentValue(RangeBase.ValueProperty, target);
            if (_vm.CurrentItem is not null)
            {
                _vm.StatusMessage = hoveredChapter is not null
                    ? $"Bookmark: {hoveredChapter.TooltipText}"
                    : $"Seek: {TimeFormatter.FormatDuration(target)}";
            }
            return;
        }

        var noteHit = VideoNotesOverlay.UpdateHover(pt);
        if (noteHit.Note is not null)
        {
            VideoChapterMarkers.ClearHover();
            VideoSeekHost.ToolTip = null;
            VideoSeekHost.Cursor = Cursors.Hand;
            ShowNoteHoverPreview(noteHit.Note, noteHit.AnchorX);
            return;
        }

        HideNoteHoverPreview();

        if (pt.Y >= 18.0)
        {
            VideoSeekHost.Cursor = Cursors.Hand;
            var hoveredChapter = VideoChapterMarkers.UpdateHover(e.GetPosition(VideoSlider).X, hitRadius: 7.0);
            VideoSeekHost.ToolTip = hoveredChapter?.TooltipText;
        }
        else
        {
            VideoSeekHost.Cursor = Cursors.Arrow;
            VideoChapterMarkers.ClearHover();
            VideoSeekHost.ToolTip = null;
        }
    }

    private void VideoSeekHost_MouseLeave(object sender, MouseEventArgs e)
    {
        HideNoteHoverPreview();
        VideoNotesOverlay.ClearHover();
        VideoChapterMarkers.ClearHover();
        VideoSeekHost.ToolTip = null;
        VideoSeekHost.Cursor = Cursors.Arrow;
    }

    private void VideoSeekHost_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingVideoSlider) return;

        double mouseX = e.GetPosition(VideoSlider).X;
        bool isClickOnPin = _videoDownMarker is not null && Math.Abs(mouseX - _videoMouseDownX) <= 5.0;
        double target = isClickOnPin ? _videoDownMarker!.Position : ComputeSliderValueFromMouse(VideoSlider, e);

        _videoDownMarker = null;
        _pendingVideoSeek = target;
        _isDraggingVideoSlider = false;
        if (VideoSeekHost.IsMouseCaptured) VideoSeekHost.ReleaseMouseCapture();
        e.Handled = true;

        CommitVideoSeek(target, exitHighlightsIfOutside: true);
    }

    private void VideoSeekHost_LostCapture(object sender, MouseEventArgs e)
    {
        if (!_isDraggingVideoSlider) return;
        _videoDownMarker = null;
        _isDraggingVideoSlider = false;
        CommitVideoSeek(_pendingVideoSeek, exitHighlightsIfOutside: true);
    }

    private void VideoSeekHost_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_vm.CurrentItem is null) return;

        HideNoteHoverPreview();
        Point pt = e.GetPosition(VideoSeekHost);
        var hitNote = VideoNotesOverlay.HitTestNote(pt).Note;
        e.Handled = true;

        var menu = new ContextMenu();
        if (hitNote is not null)
        {
            var captured = hitNote;

            var editItem = new MenuItem { Header = "Open / Edit Note (no jump, no pause)" };
            editItem.Click += (_, _) => OpenEditNoteWithoutPausing(captured);
            menu.Items.Add(editItem);

            var playItem = new MenuItem { Header = $"▶ Play from Note ({captured.TimeText})" };
            playItem.Click += (_, _) => JumpAndPlayNote(_vm.CurrentItem, captured);
            menu.Items.Add(playItem);

            menu.Items.Add(new Separator());

            var delItem = new MenuItem { Header = "× Delete Note" };
            delItem.Click += (_, _) => DeleteNoteById(captured.Id);
            menu.Items.Add(delItem);
        }
        else
        {
            double clickedSec = ComputeSliderValueFromMouse(VideoSlider, e);
            var addHere = new MenuItem { Header = $"+ Add Note at {TimeFormatter.FormatDuration(clickedSec)}" };
            addHere.Click += (_, _) => AddNoteAtTimestamp(clickedSec);
            menu.Items.Add(addHere);
        }

        menu.PlacementTarget = VideoSeekHost;
        menu.IsOpen = true;
    }

    private void CommitVideoSeek(double seconds, bool exitHighlightsIfOutside = true)
    {
        if (_vm.CurrentItem is null) return;

        double dur = _vm.CurrentItem.Model.DurationSeconds;
        if (dur <= 0.01 && _engine.IsInitialized)
            dur = _engine.GetCurrentDuration();

        double clamped = dur > 0.01 ? Math.Clamp(seconds, 0.0, dur) : Math.Max(0.0, seconds);

        bool switchedToFull = false;
        if (exitHighlightsIfOutside &&
            _vm.SegmentMode == SegmentPlaybackMode.HighlightsOnly &&
            !SegmentTimelineService.IsTimestampInHighlight(_vm.CurrentItem.Model.Segments, clamped, 0.75))
        {
            _vm.SegmentMode = SegmentPlaybackMode.ApplySkips;
            switchedToFull = true;
        }

        _seekGraceUntilUtc = DateTime.UtcNow.AddMilliseconds(600);

        var (ok, err) = _engine.SeekAbsolute(clamped);
        if (!ok && _vm.SelectedPlaylist is not null)
        {
            PlayMediaItem(_vm.SelectedPlaylist, _vm.CurrentItem, autoPlay: true, explicitStartSeconds: clamped);
            return;
        }

        _vm.UpdateLivePlayback(clamped, dur > 0.01 ? dur : _vm.CurrentItem.Model.DurationSeconds);
        _vm.UpdateCourseReelPlayhead(_vm.CurrentItem.Id, clamped);
        VideoSlider.SetCurrentValue(RangeBase.ValueProperty, clamped);
        _vm.StatusMessage = ok
            ? (switchedToFull
                ? $"Full Course mode · {_vm.CurrentItem.Title} ({TimeFormatter.FormatDuration(clamped)})"
                : $"Playing · {_vm.CurrentItem.Title} ({TimeFormatter.FormatDuration(clamped)})")
            : $"Seek error: {err}";
        PersistActiveProgress(forceSnapshot: true);
    }

    // --------------------------------------------------------------------------
    // Whole-Course Overview Seek Bar (Highlights + Skips + Comment Bubbles)
    // --------------------------------------------------------------------------
    private void ShowCourseNoteHoverPreview(CourseTimelineNote cNote, double anchorX)
    {
        string firstLine = cNote.Note.FirstLine;
        CourseNoteHoverEpText.Text = $"#{cNote.EpisodeNumber}";
        CourseNoteHoverTimeText.Text = cNote.Note.TimeText;
        CourseNoteHoverLineText.Text = firstLine;
        CourseNoteHoverLineText.FlowDirection = ContainsRtlChars(firstLine)
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;

        double hostWidth = Math.Max(220.0, CourseSeekHost.ActualWidth);
        double approxWidth = Math.Min(400.0, 118.0 + firstLine.Length * 7.2);
        CourseNoteHoverPopup.HorizontalOffset = Math.Clamp(anchorX - (approxWidth * 0.5), 4.0, Math.Max(4.0, hostWidth - approxWidth - 4.0));
        CourseNoteHoverPopup.VerticalOffset = -34.0;
        if (!CourseNoteHoverPopup.IsOpen)
            CourseNoteHoverPopup.IsOpen = true;
    }

    private void HideCourseNoteHoverPreview()
    {
        if (CourseNoteHoverPopup.IsOpen)
            CourseNoteHoverPopup.IsOpen = false;
    }

    private void CourseSeekHost_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_vm.SelectedPlaylist is null || _vm.SelectedPlaylist.Items.Count == 0) return;

        Point pt = e.GetPosition(CourseSeekHost);
        var noteHit = CourseAnnotationsOverlay.HitTestNote(pt);

        if (noteHit.Item is not null && pt.Y <= 21.0)
        {
            HideCourseNoteHoverPreview();
            OpenCourseTimelineNoteWithoutJumping(noteHit.Item);
            e.Handled = true;
            return;
        }

        if (pt.Y < 16.0)
        {
            e.Handled = true;
            return;
        }

        HideCourseNoteHoverPreview();
        double mouseX = e.GetPosition(CourseSlider).X;
        _courseMouseDownX = mouseX;
        _courseDownMarker = _vm.SelectedPlaylist.Items.Count <= 30
            ? CourseEpisodeMarkers.HitTestMarker(mouseX, hitRadius: 7.0)
            : null;

        double target = _courseDownMarker?.Position ?? ComputeSliderValueFromMouse(CourseSlider, e);
        _isDraggingCourseSlider = true;
        _pendingCourseSeek = target;
        CourseSlider.SetCurrentValue(RangeBase.ValueProperty, target);
        CourseSeekHost.CaptureMouse();
        e.Handled = true;
    }

    private void CourseSeekHost_MouseMove(object sender, MouseEventArgs e)
    {
        Point pt = e.GetPosition(CourseSeekHost);

        if (_isDraggingCourseSlider && e.LeftButton == MouseButtonState.Pressed)
        {
            HideCourseNoteHoverPreview();
            double target = ComputeSliderValueFromMouse(CourseSlider, e);
            _pendingCourseSeek = target;
            CourseSlider.SetCurrentValue(RangeBase.ValueProperty, target);

            var (previewItem, offset) = _vm.ResolveCourseSeekTarget(target);
            if (previewItem is not null)
                _vm.StatusMessage = $"Jump to #{previewItem.DisplayIndex} {previewItem.Title} ({TimeFormatter.FormatDuration(offset)})";
            return;
        }

        var (noteHit, segHit) = CourseAnnotationsOverlay.UpdateHover(pt);
        if (noteHit.Item is not null)
        {
            CourseEpisodeMarkers.ClearHover();
            CourseSeekHost.ToolTip = null;
            CourseSeekHost.Cursor = Cursors.Hand;
            ShowCourseNoteHoverPreview(noteHit.Item, noteHit.AnchorX);
            return;
        }

        HideCourseNoteHoverPreview();

        if (segHit is not null)
        {
            CourseEpisodeMarkers.ClearHover();
            CourseSeekHost.Cursor = Cursors.Hand;
            string kindLabel = segHit.Kind == VideoSegmentKind.Highlight ? "Highlight" : "Skip";
            string span = $"{TimeFormatter.FormatDuration(segHit.LocalStartSeconds)}–{TimeFormatter.FormatDuration(segHit.LocalEndSeconds)}";
            CourseSeekHost.ToolTip = $"{kindLabel} · #{segHit.EpisodeNumber} {segHit.EpisodeTitle} ({span})";
            return;
        }

        if (pt.Y >= 16.0)
        {
            CourseSeekHost.Cursor = Cursors.Hand;
            var hoveredEp = CourseEpisodeMarkers.UpdateHover(e.GetPosition(CourseSlider).X, hitRadius: 7.0);
            CourseSeekHost.ToolTip = hoveredEp?.TooltipText;
        }
        else
        {
            CourseSeekHost.Cursor = Cursors.Arrow;
            CourseEpisodeMarkers.ClearHover();
            CourseSeekHost.ToolTip = null;
        }
    }

    private void CourseSeekHost_MouseLeave(object sender, MouseEventArgs e)
    {
        HideCourseNoteHoverPreview();
        CourseAnnotationsOverlay.ClearHover();
        CourseEpisodeMarkers.ClearHover();
        CourseSeekHost.ToolTip = null;
        CourseSeekHost.Cursor = Cursors.Arrow;
    }

    private void CourseSeekHost_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingCourseSlider) return;

        double mouseX = e.GetPosition(CourseSlider).X;
        bool isClickOnPin = _courseDownMarker is not null && Math.Abs(mouseX - _courseMouseDownX) <= 5.0;
        double target = isClickOnPin ? _courseDownMarker!.Position : ComputeSliderValueFromMouse(CourseSlider, e);

        _courseDownMarker = null;
        _pendingCourseSeek = target;
        _isDraggingCourseSlider = false;
        if (CourseSeekHost.IsMouseCaptured) CourseSeekHost.ReleaseMouseCapture();
        e.Handled = true;

        CommitCourseSeek(target);
    }

    private void CourseSeekHost_LostCapture(object sender, MouseEventArgs e)
    {
        if (!_isDraggingCourseSlider) return;
        _courseDownMarker = null;
        _isDraggingCourseSlider = false;
        CommitCourseSeek(_pendingCourseSeek);
    }

    private void CourseSeekHost_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_vm.SelectedPlaylist is null) return;

        HideCourseNoteHoverPreview();
        Point pt = e.GetPosition(CourseSeekHost);
        var hitNote = CourseAnnotationsOverlay.HitTestNote(pt).Item;
        if (hitNote is null) return;

        e.Handled = true;
        var captured = hitNote;
        var menu = new ContextMenu();

        var editItem = new MenuItem { Header = "Open / Edit Note (no jump, no pause)" };
        editItem.Click += (_, _) => OpenCourseTimelineNoteWithoutJumping(captured);
        menu.Items.Add(editItem);

        var playItem = new MenuItem { Header = $"▶ Play #{captured.EpisodeNumber} from {captured.Note.TimeText}" };
        playItem.Click += (_, _) => JumpToCourseTimelineNote(captured, openEditor: false);
        menu.Items.Add(playItem);

        menu.Items.Add(new Separator());

        var delItem = new MenuItem { Header = "× Delete Note" };
        delItem.Click += (_, _) => DeleteCourseNoteById(captured.MediaItemId, captured.Note.Id);
        menu.Items.Add(delItem);

        menu.PlacementTarget = CourseSeekHost;
        menu.IsOpen = true;
    }

    private void CommitCourseSeek(double targetCourseSeconds)
    {
        if (_vm.SelectedPlaylist is null) return;
        var (targetItem, offset) = _vm.ResolveCourseSeekTarget(targetCourseSeconds);
        if (targetItem is null) return;

        bool switchedToFull = false;
        if (_vm.SegmentMode == SegmentPlaybackMode.HighlightsOnly &&
            !SegmentTimelineService.IsTimestampInHighlight(targetItem.Model.Segments, offset, 0.75))
        {
            _vm.SegmentMode = SegmentPlaybackMode.ApplySkips;
            switchedToFull = true;
        }

        _seekGraceUntilUtc = DateTime.UtcNow.AddMilliseconds(600);

        if (_vm.CurrentItem?.Id == targetItem.Id)
        {
            CommitVideoSeek(offset, exitHighlightsIfOutside: false);
        }
        else
        {
            PlayMediaItem(_vm.SelectedPlaylist, targetItem, autoPlay: true, explicitStartSeconds: offset);
            _vm.UpdateCourseReelPlayhead(targetItem.Id, offset);
            _vm.StatusMessage = switchedToFull
                ? $"Full Course mode · #{targetItem.DisplayIndex} {targetItem.Title} ({TimeFormatter.FormatDuration(offset)})"
                : $"Jumped to #{targetItem.DisplayIndex} {targetItem.Title} ({TimeFormatter.FormatDuration(offset)})";
        }
    }

    // --------------------------------------------------------------------------
    // Embedded Video Bookmarks (Chapters), Transport, Speed Popover & Audio Controls
    // --------------------------------------------------------------------------
    private void PrevChapter_Click(object sender, RoutedEventArgs e) => JumpToPreviousChapter();
    private void NextChapter_Click(object sender, RoutedEventArgs e) => JumpToNextChapter();

    private void JumpToPreviousChapter()
    {
        if (!_vm.HasVideoChapters || _vm.CurrentItem is null) return;
        double now = _engine.IsInitialized ? _engine.GetCurrentPosition() : _vm.CurrentItem.Model.PositionSeconds;
        var target = _vm.GetPreviousChapterTarget(now);
        if (target is null) return;

        CommitVideoSeek(target.StartSeconds);
        _vm.StatusMessage = $"Bookmark {target.Index + 1}/{_vm.CurrentChapters.Count}: {target.DisplayTitle} ({target.TimeText})";
    }

    private void JumpToNextChapter()
    {
        if (!_vm.HasVideoChapters || _vm.CurrentItem is null) return;
        double now = _engine.IsInitialized ? _engine.GetCurrentPosition() : _vm.CurrentItem.Model.PositionSeconds;
        var target = _vm.GetNextChapterTarget(now);
        if (target is null)
        {
            _vm.StatusMessage = "Already at the last bookmark of this video";
            return;
        }

        CommitVideoSeek(target.StartSeconds);
        _vm.StatusMessage = $"Bookmark {target.Index + 1}/{_vm.CurrentChapters.Count}: {target.DisplayTitle} ({target.TimeText})";
    }

    private void ChaptersMenu_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.HasVideoChapters) return;

        double now = _engine.IsInitialized ? _engine.GetCurrentPosition() : (_vm.CurrentItem?.Model.PositionSeconds ?? 0);
        var active = _vm.GetActiveChapter(now);
        var menu = new ContextMenu();

        foreach (var ch in _vm.CurrentChapters)
        {
            var mi = new MenuItem
            {
                Header = ch.MenuLabel,
                IsChecked = active is not null && active.Index == ch.Index
            };
            var captured = ch;
            mi.Click += (_, _) =>
            {
                CommitVideoSeek(captured.StartSeconds);
                _vm.StatusMessage = $"Bookmark {captured.Index + 1}/{_vm.CurrentChapters.Count}: {captured.DisplayTitle} ({captured.TimeText})";
            };
            menu.Items.Add(mi);
        }

        menu.PlacementTarget = BookmarksButton;
        menu.IsOpen = true;
    }

    private void PlayPause_Click(object sender, RoutedEventArgs e) => TogglePlayPauseAction();

    private async void StopPlayback_Click(object sender, RoutedEventArgs e)
    {
        await StopPlaybackAndResetToIdleAsync(deselectPlaylist: true, statusMessage: "Playback stopped", saveState: true);
    }

    internal async Task StopPlaybackAndResetToIdleAsync(bool deselectPlaylist = true, string? statusMessage = null, bool saveState = false)
    {
        if (_vm.IsTranscribing)
            TranscribeVideoButton_Click(this, new RoutedEventArgs());

        if (_vm.HasUndoSegment)
            DismissUndoBanner_Click(this, new RoutedEventArgs());

        NoteHoverPopup.IsOpen = false;
        CourseNoteHoverPopup.IsOpen = false;
        ReelHoverPopup.IsOpen = false;
        SpeedPopup.IsOpen = false;
        SubtitleSizePopup.IsOpen = false;
        AudioEnhancerPopup.IsOpen = false;
        ResetSmartAutoSubPromptForCurrentMedia();

        await _engine.StopAndReleaseFileAsync();
        _engine.SetAudioEnhancerSettings(AudioEnhancerSettings.Default);
        _vm.ResetAllCourseAndMediaStateToIdle(deselectPlaylist);
        UpdateStageVisualMode();

        if (saveState)
            _memoryStore.SaveFullState(_vm.State, forceSnapshot: true, allowEmptyOverwrite: true);

        if (!string.IsNullOrWhiteSpace(statusMessage))
            _vm.StatusMessage = statusMessage;
    }

    private void TogglePlayPauseAction()
    {
        if (_vm.CurrentItem is null && _vm.SelectedPlaylist?.Model.ResumeItem is { } resume)
        {
            var itemVm = _vm.SelectedPlaylist.Items.FirstOrDefault(i => i.Id == resume.Id);
            if (itemVm is not null) { PlayMediaItem(_vm.SelectedPlaylist, itemVm, autoPlay: true); return; }
        }
        if (!_vm.HasActiveMedia) return;
        _engine.TogglePlayPause();
        _vm.IsPlaying = !_engine.IsPaused;
    }

    private void Rewind10_Click(object sender, RoutedEventArgs e) => _engine.SeekRelative(-10);
    private void Forward10_Click(object sender, RoutedEventArgs e) => _engine.SeekRelative(+10);
    private void PrevEpisode_Click(object sender, RoutedEventArgs e) => PlayAdjacentEpisode(-1);
    private void NextEpisode_Click(object sender, RoutedEventArgs e) => PlayAdjacentEpisode(+1);

    private void PlayAdjacentEpisode(int delta)
    {
        if (_vm.SelectedPlaylist is null || _vm.SelectedPlaylist.Items.Count == 0) return;
        int currentIdx = _vm.CurrentItem is not null ? _vm.SelectedPlaylist.Items.IndexOf(_vm.CurrentItem) : 0;
        int nextIdx = currentIdx + delta;
        if (nextIdx >= 0 && nextIdx < _vm.SelectedPlaylist.Items.Count)
            PlayMediaItem(_vm.SelectedPlaylist, _vm.SelectedPlaylist.Items[nextIdx], autoPlay: true, explicitStartSeconds: 0.0);
    }

    private void SpeedPill_Click(object sender, RoutedEventArgs e) => SpeedPopup.IsOpen = !SpeedPopup.IsOpen;

    private void SpeedPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string raw } &&
            double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
        {
            ApplyUserSpeedChange(val, forceSnapshot: true);
            SpeedPopup.IsOpen = false;
        SubtitleSizePopup.IsOpen = false;
        AudioEnhancerPopup.IsOpen = false;
        ResetSmartAutoSubPromptForCurrentMedia();
        }
    }

    private void SpeedSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isSyncingSpeedUi || !IsLoaded) return;
        ApplyUserSpeedChange(e.NewValue, forceSnapshot: false);
    }

    private void SpeedSlider_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (_isSyncingSpeedUi || !IsLoaded) return;
        ApplyUserSpeedChange(SpeedSlider.Value, forceSnapshot: true);
    }

    private void SpeedSlider_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_isSyncingSpeedUi || !IsLoaded) return;
        _ = Dispatcher.BeginInvoke(
            new Action(() => ApplyUserSpeedChange(SpeedSlider.Value, forceSnapshot: true)),
            DispatcherPriority.Input);
    }

    private void SpeedReset_Click(object sender, RoutedEventArgs e) =>
        ApplyUserSpeedChange(1.0, forceSnapshot: true);

    private void AdjustPlaybackSpeed(double delta) =>
        ApplyUserSpeedChange(_vm.PlaybackSpeed + delta, forceSnapshot: true);

    private void ApplyUserSpeedChange(double rawSpeed, bool forceSnapshot)
    {
        double normalized = CoursePlaylist.NormalizeSpeed(rawSpeed);

        _isSyncingSpeedUi = true;
        _vm.PlaybackSpeed = normalized;
        _vm.NotifyMediaPillStates();
        _isSyncingSpeedUi = false;

        if (_engine.IsInitialized)
            _engine.SetSpeed(normalized);

        string speedStr = normalized.ToString("0.0", CultureInfo.InvariantCulture) + "x";
        _vm.StatusMessage = Math.Abs(normalized - 1.0) < 0.01
            ? "Playback speed reset to 1.0x"
            : (_vm.SelectedPlaylist is not null
                ? $"Course speed: {speedStr} ({_vm.SelectedPlaylist.Name})"
                : $"Speed: {speedStr}");

        try
        {
            _memoryStore.SavePlaylistSpeed(_vm.State, _vm.SelectedPlaylist?.Model, forceSnapshot);
            _vm.MemoryStatusText = $"Saved {DateTime.Now:HH:mm:ss}";
        }
        catch { }
    }

    private void Subtitles_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var existingSubTracks = _currentTracks.Where(t => t.Type == "sub").ToList();
        bool hasAnySubtitleReady = existingSubTracks.Count > 0 || _vm.HasTranscriptCues;
        bool promoteOfflineGen = !hasAnySubtitleReady && _vm.CurrentItem is not null;

        if (promoteOfflineGen)
        {
            AppendPrimaryOfflineSubtitleItems(menu);
            menu.Items.Add(new Separator());
        }

        var toggleItem = new MenuItem { Header = _vm.SubtitlesEnabled ? "Hide Subtitles" : "Show Subtitles" };
        toggleItem.Click += (_, _) =>
        {
            _vm.SubtitlesEnabled = !_vm.SubtitlesEnabled;
            _engine.SetSubtitlesVisible(_vm.SubtitlesEnabled);
            _vm.NotifyAudioSubtitleOverlayChanged();
            _memoryStore.SaveFullState(_vm.State, forceSnapshot: false);
        };
        menu.Items.Add(toggleItem);

        var subTracks = _currentTracks.Where(t => t.Type == "sub").ToList();
        if (subTracks.Count > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var tr in subTracks)
            {
                var mi = new MenuItem { Header = tr.DisplayLabel, IsChecked = tr.IsSelected };
                mi.Click += (_, _) =>
                {
                    _vm.SubtitlesEnabled = true;
                    _engine.SetSubtitlesVisible(true);
                    _engine.SelectSubtitleTrack(tr.Id);
                    _engine.RefreshTracks();
                };
                menu.Items.Add(mi);
            }
        }

        menu.Items.Add(new Separator());
        var loadSub = new MenuItem { Header = "Load External Subtitle (.srt / .ass / .vtt)..." };
        loadSub.Click += (_, _) =>
        {
            var dlg = new OpenFileDialog { Filter = "Subtitles|*.srt;*.ass;*.ssa;*.vtt;*.sub|All Files|*.*" };
            if (dlg.ShowDialog(this) == true)
            {
                _engine.AddExternalSubtitle(dlg.FileName);
                _vm.SubtitlesEnabled = true;
                _engine.SetSubtitlesVisible(true);
            }
        };
        menu.Items.Add(loadSub);

        AppendTranscriptMenuItems(menu, skipPrimaryGenerate: promoteOfflineGen);
        menu.PlacementTarget = SubtitlesButton;
        menu.IsOpen = true;
    }

    private void Boost_Click(object sender, RoutedEventArgs e)
    {
        _vm.BoostMode = AudioBoostProfile.NextMode(_vm.BoostMode);
        _vm.NotifyMediaPillStates();
        var (ok, _) = _engine.SetAudioBoostMode(_vm.BoostMode);
        _vm.StatusMessage = ok
            ? $"Audio mode: {_vm.BoostLabel}"
            : "Audio boost filter unavailable";
        _memoryStore.SaveFullState(_vm.State, forceSnapshot: false);
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) =>
        _engine.SetVolume(e.NewValue);

    private void MuteToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Volume > 0.1)
        {
            _volumeBeforeMute = _vm.Volume;
            _vm.Volume = 0;
        }
        else
        {
            _vm.Volume = _volumeBeforeMute > 5 ? _volumeBeforeMute : 100;
        }
        _engine.SetVolume(_vm.Volume);
    }

    private void MemoryFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new MemorySettingsDialog(
            currentPath: _memoryStore.MemoryDirectory,
            onBackupNow: () =>
            {
                FlushMemoryOnShutdown();
                _vm.MemoryStatusText = $"Backed up {DateTime.Now:HH:mm:ss}";
            },
            onSelectNewFolder: newDir =>
            {
                FlushMemoryOnShutdown();
                var restored = _memoryStore.SwitchMemoryDirectory(newDir, persistPointer: true);
                _isSyncingSpeedUi = true;
                _vm.LoadFromState(restored, _memoryStore.MemoryDirectory);
                _isSyncingSpeedUi = false;
                ApplySavedEnginePreferences();
                _vm.NotifyMediaPillStates();
                RefreshFolderWatchersAndSyncAll(showStatusWhenUnchanged: false);
                foreach (var pl in _vm.Playlists) _ = ProbePlaylistInBackgroundAsync(pl);
                _vm.StatusMessage = $"Restored {_vm.Playlists.Count} playlist(s) from Memory folder";
                return true;
            })
        { Owner = this };

        dlg.ShowDialog();
    }
}





