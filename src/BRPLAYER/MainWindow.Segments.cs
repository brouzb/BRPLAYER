using System.Windows;
using System.Windows.Threading;
using BRPLAYER.Helpers;
using BRPLAYER.Models;
using BRPLAYER.Services;

namespace BRPLAYER;

public partial class MainWindow
{
    private PlayerKeyboardRouter? _keyboardRouter;
    private DateTime _segmentJumpCooldownUntilUtc = DateTime.MinValue;
    private VideoSegmentKind? _mouseMarkKind;
    private double _mouseMarkStartSec;
    private DeletedSegmentsUndoState? _pendingUndoSegments;
    private DispatcherTimer? _undoBannerTimer;

    private sealed record DeletedSegmentsUndoState(string MediaItemId, List<VideoSegment> RemovedSegments, string Description);

    private void InitializeKeyboardAndSegmentControllers()
    {
        _keyboardRouter = new PlayerKeyboardRouter(
            owner: this,
            isFullscreenProvider: () => _isFullscreen,
            onCommand: HandleShortcutCommand);
        _keyboardRouter.Attach();
    }

    private void DisposeKeyboardAndSegmentControllers()
    {
        CancelMouseMarking();
        try { _keyboardRouter?.Dispose(); } catch { }
        _keyboardRouter = null;
    }

    private void CancelOrCommitHoldPaint() => CancelMouseMarking();

    private void CancelMouseMarking()
    {
        _mouseMarkKind = null;
        _vm.ActiveMouseMarkKind = null;
        _vm.LivePaintPreviewSegment = null;
        _vm.IsLivePreviewErase = false;
    }

    // --------------------------------------------------------------------------
    // 100% Mouse-Driven Highlight (+HL) & Skip (+Skip) Marking (Works in ALL Window Modes)
    // --------------------------------------------------------------------------
    private void MarkHighlightButton_Click(object sender, RoutedEventArgs e) =>
        ToggleMouseMark(VideoSegmentKind.Highlight);

    private void MarkSkipButton_Click(object sender, RoutedEventArgs e) =>
        ToggleMouseMark(VideoSegmentKind.Skip);

    private void ToggleMouseMark(VideoSegmentKind kind)
    {
        if (!_vm.HasActiveMedia || _vm.CurrentItem is null)
        {
            _vm.StatusMessage = "Play a video first to mark a section";
            return;
        }

        var item = _vm.CurrentItem.Model;
        double dur = item.DurationSeconds > 0.1
            ? item.DurationSeconds
            : (_engine.IsInitialized ? _engine.GetCurrentDuration() : 0.0);
        double now = _engine.IsInitialized ? _engine.GetCurrentPosition() : item.PositionSeconds;
        now = Math.Max(0.0, now);

        string kindName = kind == VideoSegmentKind.Highlight ? "Highlight" : "Skip";

        // 1. Clicking the active button a 2nd time commits the marked range
        if (_mouseMarkKind == kind)
        {
            double start = Math.Min(_mouseMarkStartSec, now);
            double end = Math.Max(_mouseMarkStartSec, now);
            if (end - start < 0.5)
                end = dur > 0.5 ? Math.Min(dur, start + 5.0) : start + 5.0;

            CancelMouseMarking();
            if (SegmentTimelineService.PaintRange(item.Segments, kind, start, end, dur))
            {
                _vm.RefreshCurrentVideoSegments();
                string span = $"{TimeFormatter.FormatDuration(start)}–{TimeFormatter.FormatDuration(end)}";
                SaveSegmentsAndNotify(item, $"Saved {kindName} ({span}) · Drag handles on track to fine-tune");
            }
            return;
        }

        // If switching from the other mark type, cancel previous cleanly
        if (_mouseMarkKind.HasValue)
            CancelMouseMarking();

        // 2. If video is Paused, immediately drop a ready-to-resize 10s segment at current time
        if (!_vm.IsPlaying)
        {
            double end = dur > 1.0 ? Math.Min(dur, now + 10.0) : now + 10.0;
            double start = (end - now < 2.0 && now > 5.0) ? Math.Max(0.0, now - 10.0) : now;
            if (SegmentTimelineService.PaintRange(item.Segments, kind, start, end, dur))
            {
                _vm.RefreshCurrentVideoSegments();
                string span = $"{TimeFormatter.FormatDuration(start)}–{TimeFormatter.FormatDuration(end)}";
                SaveSegmentsAndNotify(item, $"Added {kindName} ({span}) · Drag edge handles on the track to adjust");
            }
            return;
        }

        // 3. If video is Playing, start live growing mark until user clicks Stop
        _mouseMarkKind = kind;
        _mouseMarkStartSec = now;
        _vm.ActiveMouseMarkKind = kind;
        _vm.IsLivePreviewErase = false;
        _vm.LivePaintPreviewSegment = new VideoSegment { Kind = kind, StartSeconds = now, EndSeconds = now + 0.5 };
        _vm.StatusMessage = $"Marking {kindName} from {TimeFormatter.FormatDuration(now)} — click again to finish";
    }

    private void UpdateMouseMarkLivePreview(double currentPos)
    {
        if (!_mouseMarkKind.HasValue) return;
        double start = Math.Min(_mouseMarkStartSec, currentPos);
        double end = Math.Max(_mouseMarkStartSec, currentPos);
        _vm.LivePaintPreviewSegment = new VideoSegment
        {
            Kind = _mouseMarkKind.Value,
            StartSeconds = start,
            EndSeconds = Math.Max(start + 0.3, end)
        };
    }

    private void EvaluateSegmentPlaybackAt(double currentPos)
    {
        if (_isClosingHandled || !_vm.IsPlaying || _vm.CurrentItem is null) return;
        if (_mouseMarkKind.HasValue) return;
        if (DateTime.UtcNow < _segmentJumpCooldownUntilUtc || DateTime.UtcNow < _seekGraceUntilUtc) return;

        var segs = _vm.CurrentItem.Model.Segments;

        // In Course Highlights-Only mode, if the current episode has NO highlights at all, jump to the next highlighted episode
        if (_vm.SegmentMode == SegmentPlaybackMode.HighlightsOnly &&
            !segs.Any(s => s.Kind == VideoSegmentKind.Highlight && s.DurationSeconds >= SegmentTimelineService.MinSegmentLength))
        {
            AdvanceToNextCourseHighlightOrFinish();
            return;
        }

        if (segs.Count == 0) return;

        double dur = _vm.CurrentItem.Model.DurationSeconds;
        var decision = SegmentTimelineService.EvaluatePlaybackAction(segs, _vm.SegmentMode, currentPos, dur);

        if (decision.ShouldJump)
        {
            _segmentJumpCooldownUntilUtc = DateTime.UtcNow.AddMilliseconds(650);
            _seekGraceUntilUtc = DateTime.UtcNow.AddMilliseconds(500);
            _engine.SeekAbsolute(decision.TargetSeconds);
            _vm.UpdateLivePlayback(decision.TargetSeconds, dur);
            _vm.StatusMessage = $"{decision.Reason} → {TimeFormatter.FormatDuration(decision.TargetSeconds)}";
        }
        else if (decision.ReachedEndOfHighlights)
        {
            AdvanceToNextCourseHighlightOrFinish();
        }
    }

    private void AdvanceToNextCourseHighlightOrFinish()
    {
        if (_vm.SelectedPlaylist is null) return;

        _segmentJumpCooldownUntilUtc = DateTime.UtcNow.AddMilliseconds(900);
        var nextTarget = SegmentTimelineService.FindNextHighlightedItemAfter(
            _vm.SelectedPlaylist.Model,
            _vm.CurrentItem?.Id,
            requireFileExistsOnDisk: true);

        if (nextTarget is not null)
        {
            var nextVm = _vm.SelectedPlaylist.Items.FirstOrDefault(i => i.Id == nextTarget.Item.Id);
            if (nextVm is not null)
            {
                PlayMediaItem(_vm.SelectedPlaylist, nextVm, autoPlay: true, explicitStartSeconds: nextTarget.StartSeconds);
                _vm.StatusMessage = $"Course Highlights → #{nextVm.DisplayIndex} {nextVm.Title} ({TimeFormatter.FormatDuration(nextTarget.StartSeconds)})";
                return;
            }
        }

        _engine.Pause();
        _vm.IsPlaying = false;
        _vm.StatusMessage = $"Finished all course highlights ({_vm.CourseHighlightCount} clips · {_vm.CourseHighlightDurationText})";
    }

    private void ToggleSkipsMode_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.SegmentMode == SegmentPlaybackMode.IgnoreSkips)
        {
            _vm.SegmentMode = SegmentPlaybackMode.ApplySkips;
            _vm.StatusMessage = "Skips: ON (red sections will always be skipped)";
        }
        else
        {
            _vm.SegmentMode = SegmentPlaybackMode.IgnoreSkips;
            _vm.StatusMessage = "Skips: OFF temporarily (red sections will play so you can inspect or edit them)";
        }
    }

    private void SelectFullCourseMode_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.SegmentMode == SegmentPlaybackMode.HighlightsOnly)
        {
            _vm.SegmentMode = SegmentPlaybackMode.ApplySkips;
            _vm.StatusMessage = "Full Course mode · Normal playback (Skips: ON)";
        }
    }

    private void SelectHighlightsMode_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.SegmentMode != SegmentPlaybackMode.HighlightsOnly)
            ToggleHighlightsMode_Click(sender, e);
    }

    private void ToggleHighlightsMode_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.SegmentMode == SegmentPlaybackMode.HighlightsOnly)
        {
            _vm.SegmentMode = SegmentPlaybackMode.ApplySkips;
            _vm.StatusMessage = "Highlights Only OFF · Normal playback (Skips: ON)";
            return;
        }

        if (_vm.SelectedPlaylist is null || !_vm.HasCourseHighlights)
        {
            _vm.StatusMessage = "No highlights in this course yet — click + HL to mark highlights";
            return;
        }

        _vm.SegmentMode = SegmentPlaybackMode.HighlightsOnly;
        _vm.StatusMessage = _vm.IsMultiFileCourse
            ? $"Course Highlights ON ({_vm.CourseHighlightCount} clips across {_vm.CourseHighlightedFileCount} file(s) · {_vm.CourseHighlightDurationText})"
            : $"Highlights Only ON ({_vm.HighlightCount} clip(s) · {_vm.CourseHighlightDurationText})";

        // 1. If current video has a highlight at or ahead of current timestamp, jump straight into it
        if (_vm.CurrentItem is not null && _vm.HighlightCount > 0)
        {
            double now = _engine.IsInitialized ? _engine.GetCurrentPosition() : _vm.CurrentItem.Model.PositionSeconds;
            var decision = SegmentTimelineService.EvaluatePlaybackAction(
                _vm.CurrentItem.Model.Segments,
                SegmentPlaybackMode.HighlightsOnly,
                now,
                _vm.CurrentItem.Model.DurationSeconds);

            if (!decision.ReachedEndOfHighlights)
            {
                if (decision.ShouldJump)
                    CommitVideoSeek(decision.TargetSeconds);
                if (!_vm.IsPlaying)
                {
                    _engine.Play();
                    _vm.IsPlaying = true;
                }
                return;
            }
        }

        // 2. Otherwise jump to the next highlighted episode in the course (or wrap to the first highlighted episode)
        var target = SegmentTimelineService.FindNextHighlightedItemAfter(_vm.SelectedPlaylist.Model, _vm.CurrentItem?.Id, requireFileExistsOnDisk: true)
                  ?? SegmentTimelineService.FindFirstHighlightedItem(_vm.SelectedPlaylist.Model, requireFileExistsOnDisk: true);

        if (target is not null)
        {
            var targetVm = _vm.SelectedPlaylist.Items.FirstOrDefault(i => i.Id == target.Item.Id);
            if (targetVm is not null)
            {
                if (_vm.CurrentItem?.Id == targetVm.Id)
                {
                    CommitVideoSeek(target.StartSeconds);
                    if (!_vm.IsPlaying) { _engine.Play(); _vm.IsPlaying = true; }
                }
                else
                {
                    PlayMediaItem(_vm.SelectedPlaylist, targetVm, autoPlay: true, explicitStartSeconds: target.StartSeconds);
                }
            }
        }
    }

    private void HandleShortcutCommand(PlayerShortcutCommand cmd)
    {
        if (_isClosingHandled) return;

        switch (cmd)
        {
            case PlayerShortcutCommand.FrameForward:
                StepFrameAction(forward: true);
                break;
            case PlayerShortcutCommand.FrameBackward:
                StepFrameAction(forward: false);
                break;
            case PlayerShortcutCommand.ToggleFullscreen:
                ToggleFullscreen();
                break;
            case PlayerShortcutCommand.ExitFullscreen when _isFullscreen:
                ToggleFullscreen();
                break;
            case PlayerShortcutCommand.PrevEpisode:
                PlayAdjacentEpisode(-1);
                break;
            case PlayerShortcutCommand.NextEpisode:
                PlayAdjacentEpisode(+1);
                break;
            case PlayerShortcutCommand.PrevChapter:
                JumpToPreviousChapter();
                break;
            case PlayerShortcutCommand.NextChapter:
                JumpToNextChapter();
                break;
            case PlayerShortcutCommand.SpeedUp:
                AdjustPlaybackSpeed(+0.1);
                break;
            case PlayerShortcutCommand.SpeedDown:
                AdjustPlaybackSpeed(-0.1);
                break;
            case PlayerShortcutCommand.SpeedReset:
                ApplyUserSpeedChange(1.0, forceSnapshot: true);
                break;
            case PlayerShortcutCommand.TogglePlayPause:
                TogglePlayPauseAction();
                break;
            case PlayerShortcutCommand.SeekBack5:
                _engine.SeekRelative(-5);
                break;
            case PlayerShortcutCommand.SeekForward5:
                _engine.SeekRelative(+5);
                break;
            case PlayerShortcutCommand.VolumeUp:
                _vm.Volume = Math.Min(250, _vm.Volume + 10);
                _engine.SetVolume(_vm.Volume);
                break;
            case PlayerShortcutCommand.VolumeDown:
                _vm.Volume = Math.Max(0, _vm.Volume - 10);
                _engine.SetVolume(_vm.Volume);
                break;
            case PlayerShortcutCommand.ToggleMute:
                MuteToggle_Click(this, new RoutedEventArgs());
                break;
        }
    }

    private void StepFrameAction(bool forward)
    {
        if (!_vm.HasActiveMedia || _vm.CurrentItem is null) return;

        var (ok, err) = forward ? _engine.StepFrameForward() : _engine.StepFrameBackward();
        if (ok)
        {
            _vm.IsPlaying = false;
            double pos = _engine.GetCurrentPosition();
            if (pos >= 0)
                _vm.UpdateLivePlayback(pos, _vm.CurrentItem.Model.DurationSeconds);

            _vm.StatusMessage = forward
                ? $"Frame +1  ({TimeFormatter.FormatDuration(pos)})"
                : $"Frame -1  ({TimeFormatter.FormatDuration(pos)})";
        }
        else if (!string.IsNullOrWhiteSpace(err))
        {
            _vm.StatusMessage = $"Frame step unavailable: {err}";
        }
    }

    private void ClearAllSkips_Click(object sender, RoutedEventArgs e) =>
        ClearAllSegmentsOfKind(VideoSegmentKind.Skip);

    private void DeleteVideoSegmentById(string segmentId)
    {
        if (_vm.CurrentItem is null) return;
        var item = _vm.CurrentItem.Model;
        var existing = item.Segments.FirstOrDefault(s => s.Id == segmentId);
        if (existing is null) return;

        string kindName = existing.Kind == VideoSegmentKind.Highlight ? "Highlight" : "Skip";
        string span = $"{TimeFormatter.FormatDuration(existing.StartSeconds)}–{TimeFormatter.FormatDuration(existing.EndSeconds)}";

        var backupSeg = existing.Clone();
        if (!SegmentTimelineService.RemoveSegment(item.Segments, segmentId)) return;
        PushUndoDeletedSegments(item, new[] { backupSeg }, $"Removed {kindName} ({span})");

        _vm.RefreshCurrentVideoSegments();
        SaveSegmentsAndNotify(item, $"Removed {kindName} ({span})");
    }

    private void ResizeVideoSegment(string segmentId, double newStart, double newEnd)
    {
        if (_vm.CurrentItem is null) return;
        var item = _vm.CurrentItem.Model;
        var existing = item.Segments.FirstOrDefault(s => s.Id == segmentId);
        if (existing is null) return;

        string kindName = existing.Kind == VideoSegmentKind.Highlight ? "Highlight" : "Skip";
        double dur = item.DurationSeconds > 0.1
            ? item.DurationSeconds
            : (_engine.IsInitialized ? _engine.GetCurrentDuration() : 0.0);

        if (!SegmentTimelineService.ResizeSegment(item.Segments, segmentId, newStart, newEnd, dur))
            return;

        _vm.RefreshCurrentVideoSegments();
        string span = $"{TimeFormatter.FormatDuration(newStart)}–{TimeFormatter.FormatDuration(newEnd)}";
        SaveSegmentsAndNotify(item, $"Resized {kindName} ({span})");
    }

    private void ClearAllSegmentsOfKind(VideoSegmentKind kind)
    {
        if (_vm.CurrentItem is null) return;
        var item = _vm.CurrentItem.Model;
        var backups = item.Segments.Where(s => s.Kind == kind).Select(s => s.Clone()).ToList();
        int removed = SegmentTimelineService.ClearKind(item.Segments, kind);
        if (removed == 0) return;

        if (kind == VideoSegmentKind.Highlight && _vm.SegmentMode == SegmentPlaybackMode.HighlightsOnly)
            _vm.SegmentMode = SegmentPlaybackMode.ApplySkips;

        _vm.RefreshCurrentVideoSegments();
        string label = kind == VideoSegmentKind.Highlight ? "highlight(s)" : "skip section(s)";
        PushUndoDeletedSegments(item, backups, $"Cleared {removed} {label}");
        SaveSegmentsAndNotify(item, $"Cleared {removed} {label} from this video");
    }

    private void SaveSegmentsAndNotify(MediaItem item, string statusText)
    {
        try
        {
            _memoryStore.SaveMediaSegments(_vm.State, item, forceSnapshot: true);
            _sidecarStore.EnqueueSaveCourseSidecar(_vm.SelectedPlaylist?.Model);
            _vm.MemoryStatusText = $"Saved {DateTime.Now:HH:mm:ss}";
        }
        catch { }
        _vm.StatusMessage = statusText;
    }

    private void SaveNotesAndNotify(MediaItem item, string statusText)
    {
        try
        {
            _memoryStore.SaveMediaNotes(_vm.State, item, forceSnapshot: true);
            _sidecarStore.EnqueueSaveCourseSidecar(_vm.SelectedPlaylist?.Model);
            _vm.MemoryStatusText = $"Saved {DateTime.Now:HH:mm:ss}";
        }
        catch { }
        _vm.StatusMessage = statusText;
    }

    private void SegmentTrack_SegmentDeleted(string segmentId) =>
        DeleteVideoSegmentById(segmentId);

    private void SegmentTrack_SegmentResized(string segmentId, double newStart, double newEnd) =>
        ResizeVideoSegment(segmentId, newStart, newEnd);

    private void SegmentTrack_SegmentClicked(VideoSegment seg)
    {
        if (seg.Kind == VideoSegmentKind.Skip && _vm.SegmentMode == SegmentPlaybackMode.ApplySkips)
        {
            _vm.SegmentMode = SegmentPlaybackMode.IgnoreSkips;
            _vm.StatusMessage = "Switched Skips OFF to inspect red section";
        }
        CommitVideoSeek(seg.StartSeconds);
    }

    private void SegmentTrack_SegmentKindToggled(string segmentId)
    {
        if (_vm.CurrentItem is null) return;
        var item = _vm.CurrentItem.Model;
        double dur = item.DurationSeconds > 0.1
            ? item.DurationSeconds
            : (_engine.IsInitialized ? _engine.GetCurrentDuration() : 0.0);

        if (!SegmentTimelineService.ToggleSegmentKind(item.Segments, segmentId, dur)) return;

        _vm.RefreshCurrentVideoSegments();
        SaveSegmentsAndNotify(item, "Switched segment type (Highlight ⇄ Skip)");
    }

    private void SegmentTrack_ClearKindRequested(VideoSegmentKind kind) =>
        ClearAllSegmentsOfKind(kind);

    private void SegmentTrack_StatusHintChanged(string text) =>
        _vm.StatusMessage = text;

    private void CourseHighlightsReel_ClipClicked(CourseHighlightReelItem clip, double targetSeconds)
    {
        if (_vm.SelectedPlaylist is null) return;
        var targetVm = _vm.SelectedPlaylist.Items.FirstOrDefault(i => i.Id == clip.MediaItemId);
        if (targetVm is null) return;
        _vm.SegmentMode = SegmentPlaybackMode.HighlightsOnly;

        if (_vm.CurrentItem?.Id == targetVm.Id)
        {
            CommitVideoSeek(targetSeconds);
            if (!_vm.IsPlaying)
            {
                _engine.Play();
                _vm.IsPlaying = true;
            }
        }
        else
        {
            PlayMediaItem(_vm.SelectedPlaylist, targetVm, autoPlay: true, explicitStartSeconds: targetSeconds);
        }
        _vm.UpdateCourseReelPlayhead(targetVm.Id, targetSeconds);
        _vm.StatusMessage = $"Highlight #{clip.EpisodeNumber} {clip.EpisodeTitle} ({TimeFormatter.FormatDuration(targetSeconds)})";
    }

    private void CourseHighlightsReel_ClipResized(string mediaItemId, string segmentId, double newStart, double newEnd)
    {
        if (_vm.SelectedPlaylist is null) return;
        var targetItem = _vm.SelectedPlaylist.Model.Items.FirstOrDefault(i => i.Id == mediaItemId);
        if (targetItem is null) return;

        double dur = targetItem.DurationSeconds > 0.1
            ? targetItem.DurationSeconds
            : (_vm.CurrentItem?.Id == mediaItemId && _engine.IsInitialized ? _engine.GetCurrentDuration() : Math.Max(newEnd, 0.0));

        if (!SegmentTimelineService.ResizeSegment(targetItem.Segments, segmentId, newStart, newEnd, dur))
            return;

        _vm.RefreshCurrentVideoSegments();
        string span = $"{TimeFormatter.FormatDuration(newStart)}–{TimeFormatter.FormatDuration(newEnd)}";
        SaveSegmentsAndNotify(targetItem, $"Updated highlight ({span}) · Course Reel: {_vm.CourseHighlightDurationText}");
    }

    private void CourseHighlightsReel_ClipDeleted(string mediaItemId, string segmentId)
    {
        if (_vm.SelectedPlaylist is null) return;
        var targetItem = _vm.SelectedPlaylist.Model.Items.FirstOrDefault(i => i.Id == mediaItemId);
        if (targetItem is null) return;

        var existing = targetItem.Segments.FirstOrDefault(s => s.Id == segmentId);
        if (existing is null) return;

        string span = $"{TimeFormatter.FormatDuration(existing.StartSeconds)}–{TimeFormatter.FormatDuration(existing.EndSeconds)}";
        var backupReelSeg = existing.Clone();
        if (!SegmentTimelineService.RemoveSegment(targetItem.Segments, segmentId)) return;
        PushUndoDeletedSegments(targetItem, new[] { backupReelSeg }, $"Removed Highlight ({targetItem.Title} · {span})");

        _vm.RefreshCurrentVideoSegments();
        if (!_vm.HasCourseHighlights && _vm.SegmentMode == SegmentPlaybackMode.HighlightsOnly)
            _vm.SegmentMode = SegmentPlaybackMode.ApplySkips;

        SaveSegmentsAndNotify(targetItem, $"Removed highlight ({span}) · Course Reel: {_vm.CourseHighlightDurationText}");
    }

    private void PushUndoDeletedSegments(MediaItem item, IEnumerable<VideoSegment> removed, string description)
    {
        var list = removed.Select(s => s.Clone()).ToList();
        if (list.Count == 0) return;

        _pendingUndoSegments = new DeletedSegmentsUndoState(item.Id, list, description);
        _vm.UndoSegmentBannerText = description;

        if (_undoBannerTimer is null)
        {
            _undoBannerTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8.0) };
            _undoBannerTimer.Tick += (_, _) => ClearUndoSegmentBanner();
        }
        _undoBannerTimer.Stop();
        _undoBannerTimer.Start();
    }

    private void ClearUndoSegmentBanner()
    {
        _undoBannerTimer?.Stop();
        _pendingUndoSegments = null;
        _vm.UndoSegmentBannerText = string.Empty;
    }

    private void DismissUndoBanner_Click(object sender, RoutedEventArgs e) =>
        ClearUndoSegmentBanner();

    private void UndoSegmentDelete_Click(object sender, RoutedEventArgs e)
    {
        var undo = _pendingUndoSegments;
        ClearUndoSegmentBanner();
        if (undo is null) return;

        var targetItem = FindMediaItemViewModelById(undo.MediaItemId)?.Model;
        if (targetItem is null) return;

        foreach (var seg in undo.RemovedSegments)
        {
            if (!targetItem.Segments.Any(s => s.Id == seg.Id))
                targetItem.Segments.Add(seg.Clone());
        }
        targetItem.Segments.Sort((a, b) => a.StartSeconds.CompareTo(b.StartSeconds));

        _vm.RefreshCurrentVideoSegments();
        SaveSegmentsAndNotify(targetItem, $"Restored: {undo.Description.Replace("Removed ", "").Replace("Cleared ", "")}");
    }

    private void CourseHighlightsReel_HoverScrubChanged(bool show, double anchorX, string timeText, string epText)
    {
        if (!show)
        {
            if (ReelHoverPopup.IsOpen) ReelHoverPopup.IsOpen = false;
            return;
        }

        ReelHoverTimeText.Text = timeText;
        ReelHoverEpText.Text = epText;

        double hostWidth = Math.Max(180.0, CourseHighlightsReel.ActualWidth);
        double approxWidth = Math.Min(400.0, 32.0 + (timeText.Length + epText.Length) * 6.4);
        ReelHoverPopup.HorizontalOffset = Math.Clamp(anchorX - (approxWidth * 0.5), 2.0, Math.Max(2.0, hostWidth - approxWidth - 2.0));
        ReelHoverPopup.VerticalOffset = -32.0;
        if (!ReelHoverPopup.IsOpen)
            ReelHoverPopup.IsOpen = true;
    }
}

