using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BRPLAYER.Controls;
using BRPLAYER.Helpers;
using BRPLAYER.Models;
using BRPLAYER.Services;
using BRPLAYER.ViewModels;

namespace BRPLAYER;

public partial class MainWindow
{
    private NoteEditorDialog? _activeModelessNoteEditor;

    /// <summary>
    /// Creating a new note captures the exact current timestamp (works identically in Full Course
    /// AND Highlights Mode), pauses playback while writing, saves to SQLite + portable sidecar JSON,
    /// and resumes playback automatically.
    /// </summary>
    private void AddNoteButton_Click(object sender, RoutedEventArgs e) =>
        AddNoteAtTimestamp(explicitTimestampSeconds: null);

    private void AddNoteAtTimestamp(double? explicitTimestampSeconds)
    {
        if (!_vm.HasActiveMedia || _vm.CurrentItem is null)
        {
            _vm.StatusMessage = "Play a video first to add a note";
            return;
        }

        double ts = explicitTimestampSeconds ?? (_engine.IsInitialized
            ? _engine.GetCurrentPosition()
            : _vm.CurrentItem.Model.PositionSeconds);
        ts = Math.Max(0.0, Math.Round(ts, 2));

        bool wasPlaying = _vm.IsPlaying;
        if (wasPlaying)
        {
            _engine.Pause();
            _vm.IsPlaying = false;
        }

        try
        {
            var dlg = new NoteEditorDialog(ts, existingText: null, isEditMode: false, isModal: true)
            {
                Owner = this
            };

            if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.NoteText))
            {
                var item = _vm.CurrentItem.Model;
                item.Notes ??= new List<VideoNote>();
                item.Notes.Add(new VideoNote
                {
                    TimestampSeconds = ts,
                    Text = dlg.NoteText.Trim(),
                    CreatedUtc = DateTime.UtcNow,
                    UpdatedUtc = DateTime.UtcNow
                });
                item.Notes.Sort((a, b) => a.TimestampSeconds.CompareTo(b.TimestampSeconds));

                _vm.RefreshCurrentVideoSegments();
                SaveNotesAndNotify(item, $"Note saved at {TimeFormatter.FormatDuration(ts)}");
            }
        }
        finally
        {
            if (wasPlaying && !_isClosingHandled && _vm.CurrentItem is not null)
            {
                _engine.Play();
                _vm.IsPlaying = true;
            }
        }
    }

    /// <summary>
    /// Opens the note viewer/editor WITHOUT pausing playback and WITHOUT jumping!
    /// Playback jumps ONLY if the user explicitly clicks the Play button inside the dialog.
    /// </summary>
    private void OpenEditNoteWithoutPausing(VideoNote note, MediaItemViewModel? ownerItem = null, string? contextLabel = null)
    {
        var targetVm = ownerItem ?? _vm.CurrentItem;
        if (targetVm is null) return;

        try { _activeModelessNoteEditor?.Close(); } catch { }
        _activeModelessNoteEditor = null;

        string targetItemId = targetVm.Id;
        string targetNoteId = note.Id;
        var liveNote = targetVm.Model.Notes.FirstOrDefault(n => n.Id == targetNoteId) ?? note;

        var editor = new NoteEditorDialog(
            liveNote.TimestampSeconds,
            liveNote.Text,
            isEditMode: true,
            isModal: false,
            contextLabel: contextLabel ?? $"#{targetVm.DisplayIndex} {targetVm.Title}")
        {
            Owner = this
        };

        editor.PlayRequested += () => JumpAndPlayNote(targetVm, liveNote);

        editor.NoteSaved += updatedText =>
        {
            var matchItem = FindMediaItemViewModelById(targetItemId)?.Model;
            if (matchItem is null) return;
            var match = matchItem.Notes.FirstOrDefault(n => n.Id == targetNoteId);
            if (match is null) return;

            match.Text = updatedText.Trim();
            match.UpdatedUtc = DateTime.UtcNow;
            _vm.RefreshCurrentVideoSegments();
            SaveNotesAndNotify(matchItem, $"Updated note at {match.TimeText}");
        };

        editor.NoteDeleteRequested += () => DeleteCourseNoteById(targetItemId, targetNoteId);
        editor.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeModelessNoteEditor, editor))
                _activeModelessNoteEditor = null;
        };

        _activeModelessNoteEditor = editor;
        editor.Show();
    }

    private void OpenCourseTimelineNoteWithoutJumping(CourseTimelineNote cNote)
    {
        if (_vm.SelectedPlaylist is null) return;
        var targetVm = _vm.SelectedPlaylist.Items.FirstOrDefault(i => i.Id == cNote.MediaItemId);
        if (targetVm is null) return;

        OpenEditNoteWithoutPausing(cNote.Note, targetVm, $"#{cNote.EpisodeNumber} {cNote.EpisodeTitle}");
    }

    private void JumpAndPlayNote(MediaItemViewModel targetVm, VideoNote note)
    {
        var targetPl = _vm.Playlists.FirstOrDefault(p => p.Items.Any(i => i.Id == targetVm.Id)) ?? _vm.SelectedPlaylist;
        if (targetPl is null) return;

        double ts = note.TimestampSeconds;
        bool inHighlight = SegmentTimelineService.IsTimestampInHighlight(targetVm.Model.Segments, ts, 0.75);
        if (_vm.SegmentMode == SegmentPlaybackMode.HighlightsOnly && !inHighlight)
            _vm.SegmentMode = SegmentPlaybackMode.ApplySkips;

        if (_vm.CurrentItem?.Id == targetVm.Id)
        {
            CommitVideoSeek(ts, exitHighlightsIfOutside: false);
            if (!_vm.IsPlaying)
            {
                _engine.Play();
                _vm.IsPlaying = true;
            }
        }
        else
        {
            PlayMediaItem(targetPl, targetVm, autoPlay: true, explicitStartSeconds: ts);
        }

        _vm.UpdateCourseReelPlayhead(targetVm.Id, ts);
        _vm.StatusMessage = $"Playing from note ({note.TimeText}) · {targetVm.Title}";
    }

    private void JumpToCourseTimelineNote(CourseTimelineNote cNote, bool openEditor)
    {
        if (_vm.SelectedPlaylist is null) return;
        var targetVm = _vm.SelectedPlaylist.Items.FirstOrDefault(i => i.Id == cNote.MediaItemId);
        if (targetVm is null) return;

        var liveNote = targetVm.Model.Notes.FirstOrDefault(n => n.Id == cNote.Note.Id) ?? cNote.Note;
        JumpAndPlayNote(targetVm, liveNote);

        if (openEditor)
            OpenEditNoteWithoutPausing(liveNote, targetVm, $"#{cNote.EpisodeNumber} {cNote.EpisodeTitle}");
    }

    private MediaItemViewModel? FindMediaItemViewModelById(string mediaItemId)
    {
        foreach (var pl in _vm.Playlists)
        {
            var found = pl.Items.FirstOrDefault(i => i.Id == mediaItemId);
            if (found is not null) return found;
        }
        return null;
    }

    private void DeleteNoteById(string noteId)
    {
        if (_vm.CurrentItem is null) return;
        DeleteCourseNoteById(_vm.CurrentItem.Id, noteId);
    }

    private void DeleteCourseNoteById(string mediaItemId, string noteId)
    {
        var targetItem = FindMediaItemViewModelById(mediaItemId)?.Model;
        if (targetItem is null) return;

        var existing = targetItem.Notes.FirstOrDefault(n => n.Id == noteId);
        if (existing is null) return;

        string tsText = existing.TimeText;
        targetItem.Notes.Remove(existing);
        _vm.RefreshCurrentVideoSegments();
        SaveNotesAndNotify(targetItem, $"Deleted note from {targetItem.Title} ({tsText})");
    }

    private void ClearAllNotesInCurrentVideo()
    {
        if (_vm.CurrentItem is null) return;
        var item = _vm.CurrentItem.Model;
        int count = item.Notes.Count;
        if (count == 0) return;

        item.Notes.Clear();
        _vm.RefreshCurrentVideoSegments();
        SaveNotesAndNotify(item, $"Cleared {count} note(s) from this video");
    }

    private void AddNoteButton_RightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var menu = new ContextMenu();
        var notes = _vm.CurrentVideoNotes;

        if (notes.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "No notes in this video yet — click + Note", IsEnabled = false });
        }
        else
        {
            foreach (var n in notes)
            {
                var captured = n;
                var openItem = new MenuItem { Header = $"{captured.TimeText}  ·  {captured.FirstLine}" };
                openItem.Click += (_, _) => OpenEditNoteWithoutPausing(captured);
                menu.Items.Add(openItem);

                var playItem = new MenuItem { Header = $"    ▶ Play from {captured.TimeText}" };
                playItem.Click += (_, _) =>
                {
                    if (_vm.CurrentItem is not null) JumpAndPlayNote(_vm.CurrentItem, captured);
                };
                menu.Items.Add(playItem);

                var delItem = new MenuItem { Header = $"    × Delete ({captured.TimeText})" };
                delItem.Click += (_, _) => DeleteNoteById(captured.Id);
                menu.Items.Add(delItem);
            }

            menu.Items.Add(new Separator());
            var clearAll = new MenuItem { Header = $"× Clear All Notes ({notes.Count})" };
            clearAll.Click += (_, _) => ClearAllNotesInCurrentVideo();
            menu.Items.Add(clearAll);
        }

        menu.PlacementTarget = AddNoteButton;
        menu.IsOpen = true;
    }

    private void SegmentTrack_NoteClicked(VideoNote note) => OpenEditNoteWithoutPausing(note);
    private void SegmentTrack_NoteDeleted(string noteId) => DeleteNoteById(noteId);
    private void SegmentTrack_NoteJumpRequested(VideoNote note)
    {
        if (_vm.CurrentItem is not null) JumpAndPlayNote(_vm.CurrentItem, note);
    }

    private void ShowEpisodesTab_Click(object sender, RoutedEventArgs e)
    {
        _vm.IsTranscriptTabSelected = false;
        _vm.IsNotesTabSelected = false;
    }

    private void ShowNotesTab_Click(object sender, RoutedEventArgs e)
    {
        _vm.IsTranscriptTabSelected = false;
        _vm.IsNotesTabSelected = true;
    }

    private void NoteCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && IsInsideButton(dep)) return;
        if (sender is FrameworkElement { DataContext: VideoNote note })
            OpenEditNoteWithoutPausing(note);
    }

    private void PlayNoteRow_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { Tag: VideoNote note } && _vm.CurrentItem is not null)
            JumpAndPlayNote(_vm.CurrentItem, note);
    }

    private void EditNoteRow_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { Tag: VideoNote note })
            OpenEditNoteWithoutPausing(note);
    }

    private void DeleteNoteRow_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { Tag: VideoNote note })
            DeleteNoteById(note.Id);
    }

    private void ExportHighlights_Click(object sender, RoutedEventArgs e) =>
        OpenExportHighlightsDialog();

    private void OpenExportHighlightsDialog()
    {
        if (_vm.SelectedPlaylist is null || !_vm.HasCourseHighlights)
        {
            _vm.StatusMessage = "No highlights to export yet — click Highlight to mark highlights first";
            return;
        }

        var dlg = new ExportHighlightsDialog(_vm.SelectedPlaylist.Model, _vm.CurrentItem?.Model)
        {
            Owner = this
        };
        dlg.ShowDialog();
    }
}


