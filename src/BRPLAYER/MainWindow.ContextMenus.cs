using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BRPLAYER.Helpers;
using BRPLAYER.Models;
using BRPLAYER.Services;
using BRPLAYER.ViewModels;

namespace BRPLAYER;

public partial class MainWindow
{
    private void PlaylistFolderCard_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PlaylistViewModel plVm } targetElement)
            return;

        e.Handled = true;
        string? folderToOpen = ResolvePlaylistFolderToOpen(plVm);

        var menu = new ContextMenu();

        var openFolderItem = new MenuItem
        {
            Header = "Open Folder",
            IsEnabled = !string.IsNullOrEmpty(folderToOpen) && Directory.Exists(folderToOpen)
        };
        openFolderItem.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(folderToOpen))
                OpenFolderInExplorer(folderToOpen);
        };
        menu.Items.Add(openFolderItem);

        var syncNowItem = new MenuItem
        {
            Header = "Sync Folder Now",
            IsEnabled = !string.IsNullOrWhiteSpace(plVm.SourceFolderPath) && Directory.Exists(plVm.SourceFolderPath)
        };
        syncNowItem.Click += async (_, _) => await SyncSinglePlaylistFolderAsync(plVm, showStatusWhenUnchanged: true);
        menu.Items.Add(syncNowItem);

        var renameItem = new MenuItem { Header = "Rename Course..." };
        renameItem.Click += (_, _) => RenamePlaylistCourse(plVm);
        menu.Items.Add(renameItem);

        var pinItem = new MenuItem { Header = plVm.IsPinned ? "Unpin Course" : "Pin to Top" };
        pinItem.Click += (_, _) => TogglePinForPlaylist(plVm);
        menu.Items.Add(pinItem);

        menu.Items.Add(new Separator());

        var transcribeCourseItem = new MenuItem { Header = "Transcribe Whole Course (Offline)" };
        transcribeCourseItem.Click += (_, _) => StartTranscribeCourse(plVm);
        menu.Items.Add(transcribeCourseItem);

        var copyCourseTxtItem = new MenuItem { Header = "Copy Course Transcript (For AI)" };
        copyCourseTxtItem.Click += (_, _) => CopyPlaylistTranscript(plVm, includeTimestamps: false);
        menu.Items.Add(copyCourseTxtItem);

        menu.Items.Add(new Separator());

        var deleteItem = new MenuItem { Header = "Delete Course..." };
        deleteItem.Click += async (_, _) => await DeletePlaylistAsync(plVm);
        menu.Items.Add(deleteItem);

        menu.PlacementTarget = targetElement;
        menu.IsOpen = true;
    }

    private void EpisodeRow_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: MediaItemViewModel itemVm } targetElement ||
            _vm.SelectedPlaylist is null)
            return;

        e.Handled = true;
        var playlist = _vm.SelectedPlaylist;
        var menu = new ContextMenu();

        var showFileItem = new MenuItem
        {
            Header = "Show File in Folder",
            IsEnabled = itemVm.Model.ExistsOnDisk
        };
        showFileItem.Click += (_, _) => ShowFileInExplorer(itemVm.FilePath);
        menu.Items.Add(showFileItem);

        string? folderPath = Path.GetDirectoryName(itemVm.FilePath);
        var openDirItem = new MenuItem
        {
            Header = "Open Folder",
            IsEnabled = !string.IsNullOrEmpty(folderPath) && Directory.Exists(folderPath)
        };
        openDirItem.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(folderPath))
                OpenFolderInExplorer(folderPath);
        };
        menu.Items.Add(openDirItem);

        menu.Items.Add(new Separator());

        var transcribeLessonItem = new MenuItem
        {
            Header = $"Transcribe This Lesson ({_vm.TranscriptLanguage.ToUpperInvariant()})",
            IsEnabled = itemVm.Model.ExistsOnDisk
        };
        transcribeLessonItem.Click += (_, _) =>
        {
            if (_transcriptService is null) return;
            _vm.IsTranscriptTabSelected = true;
            _ = _transcriptService.StartBatchAsync(new[] { itemVm.Model }, _vm.TranscriptLanguage, forceRegenerate: true);
        };
        menu.Items.Add(transcribeLessonItem);

        var copyLessonTxtItem = new MenuItem { Header = "Copy Lesson Transcript (For AI)" };
        copyLessonTxtItem.Click += (_, _) =>
        {
            var data = _transcriptStore.TryLoadPreferredOrFallback(itemVm.FilePath, _vm.TranscriptLanguage, out _);
            if (data is null || data.Cues.Count == 0)
            {
                _vm.StatusMessage = "Lesson not transcribed yet — click Transcribe This Lesson";
                return;
            }
            string txt = TranscriptStore.FormatVideoForAi(itemVm.Title, data.Cues, includeTimestamps: false);
            System.Windows.Clipboard.SetText(txt);
            _vm.StatusMessage = $"Copied lesson transcript ({txt.Length:N0} chars)";
        };
        menu.Items.Add(copyLessonTxtItem);

        menu.Items.Add(new Separator());

        var toggleCompleteItem = new MenuItem
        {
            Header = itemVm.IsCompleted ? "Mark as Unwatched" : "Mark as Completed"
        };
        toggleCompleteItem.Click += (_, _) =>
        {
            itemVm.Model.IsCompleted = !itemVm.Model.IsCompleted;
            itemVm.Model.PositionSeconds = itemVm.Model.IsCompleted ? itemVm.Model.DurationSeconds : 0.0;
            itemVm.RefreshMetrics();
            playlist.RefreshMetrics();
            _vm.RecalculateProgress();
            _memoryStore.SaveFullState(_vm.State, forceSnapshot: true);
        };
        menu.Items.Add(toggleCompleteItem);

        var deleteItem = new MenuItem { Header = "Delete File..." };
        deleteItem.Click += async (_, _) => await DeleteEpisodeAsync(playlist, itemVm);
        menu.Items.Add(deleteItem);

        menu.PlacementTarget = targetElement;
        menu.IsOpen = true;
    }

    private void SkipsModeButton_RightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OpenSegmentsContextMenu(SkipsModeButton, VideoSegmentKind.Skip);
    }

    private void HighlightsModeButton_RightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OpenSegmentsContextMenu(HighlightsModeButton, VideoSegmentKind.Highlight);
    }

    private void OpenSegmentsContextMenu(UIElement target, VideoSegmentKind kind)
    {
        var menu = new ContextMenu();
        bool isSkip = kind == VideoSegmentKind.Skip;
        string kindName = isSkip ? "Skip" : "Highlight";

        var list = _vm.CurrentVideoSegments
            .Where(s => s.Kind == kind)
            .OrderBy(s => s.StartSeconds)
            .ToList();

        if (list.Count == 0)
        {
            menu.Items.Add(new MenuItem
            {
                Header = isSkip
                    ? "No skips yet"
                    : "No highlights yet",
                IsEnabled = false
            });
        }
        else
        {
            for (int i = 0; i < list.Count; i++)
            {
                var seg = list[i];
                string span = $"{TimeFormatter.FormatDuration(seg.StartSeconds)} – {TimeFormatter.FormatDuration(seg.EndSeconds)}";

                var jumpItem = new MenuItem { Header = $"#{i + 1}  {span}  (Jump)" };
                jumpItem.Click += (_, _) =>
                {
                    if (isSkip && _vm.SegmentMode == SegmentPlaybackMode.ApplySkips)
                        _vm.SegmentMode = SegmentPlaybackMode.IgnoreSkips;
                    CommitVideoSeek(seg.StartSeconds);
                };
                menu.Items.Add(jumpItem);

                var removeItem = new MenuItem { Header = $"    × Remove {kindName} #{i + 1}" };
                removeItem.Click += (_, _) => DeleteVideoSegmentById(seg.Id);
                menu.Items.Add(removeItem);
            }

            menu.Items.Add(new Separator());
            if (!isSkip)
            {
                var exportItem = new MenuItem { Header = "Export Highlights (MP4 / MP3)..." };
                exportItem.Click += (_, _) => OpenExportHighlightsDialog();
                menu.Items.Add(exportItem);
            }
            if (!isSkip)
            {
                var exportItem = new MenuItem { Header = "Export Highlights (MP4 / MP3)..." };
                exportItem.Click += (_, _) => OpenExportHighlightsDialog();
                menu.Items.Add(exportItem);
            }
            var clearAll = new MenuItem { Header = $"× Clear All {kindName}s ({list.Count})" };
            clearAll.Click += (_, _) => ClearAllSegmentsOfKind(kind);
            menu.Items.Add(clearAll);
        }

        if (!isSkip && _vm.SelectedPlaylist is not null && _vm.IsMultiFileCourse)
        {
            var highlightedEpisodes = _vm.SelectedPlaylist.Items
                .Where(ep => ep.Model.Segments.Any(s => s.Kind == VideoSegmentKind.Highlight && s.DurationSeconds >= Services.SegmentTimelineService.MinSegmentLength))
                .ToList();

            if (highlightedEpisodes.Count > 0)
            {
                menu.Items.Add(new Separator());
                var header = new MenuItem
                {
                    Header = $"Course Highlighted Lessons ({highlightedEpisodes.Count} files · {_vm.CourseHighlightDurationText})",
                    IsEnabled = false
                };
                menu.Items.Add(header);

                foreach (var ep in highlightedEpisodes.Take(25))
                {
                    var epCaptured = ep;
                    var firstHl = ep.Model.Segments
                        .Where(s => s.Kind == VideoSegmentKind.Highlight)
                        .OrderBy(s => s.StartSeconds)
                        .First();
                    int cnt = ep.Model.Segments.Count(s => s.Kind == VideoSegmentKind.Highlight);
                    double sec = ep.Model.Segments.Where(s => s.Kind == VideoSegmentKind.Highlight).Sum(s => s.DurationSeconds);

                    var epItem = new MenuItem
                    {
                        Header = $"#{ep.DisplayIndex} {ep.Title}  ({cnt} · {TimeFormatter.FormatDuration(sec)})"
                    };
                    epItem.Click += (_, _) =>
                    {
                        if (_vm.SelectedPlaylist is not null)
                            PlayMediaItem(_vm.SelectedPlaylist, epCaptured, autoPlay: true, explicitStartSeconds: firstHl.StartSeconds);
                    };
                    menu.Items.Add(epItem);
                }
            }
        }

        menu.PlacementTarget = target;
        menu.IsOpen = true;
    }

    private static string? ResolvePlaylistFolderToOpen(PlaylistViewModel plVm)
    {
        if (!string.IsNullOrWhiteSpace(plVm.SourceFolderPath) && Directory.Exists(plVm.SourceFolderPath))
            return plVm.SourceFolderPath;

        var firstExisting = plVm.Items.FirstOrDefault(i => i.Model.ExistsOnDisk);
        return firstExisting is not null ? Path.GetDirectoryName(firstExisting.FilePath) : null;
    }

    private void OpenFolderInExplorer(string folderPath)
    {
        try
        {
            if (!Directory.Exists(folderPath))
            {
                _vm.StatusMessage = $"Folder not found: {folderPath}";
                return;
            }
            Process.Start(new ProcessStartInfo { FileName = folderPath, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _vm.StatusMessage = $"Could not open folder: {ex.Message}";
        }
    }

    private void ShowFileInExplorer(string filePath)
    {
        try
        {
            if (!File.Exists(filePath))
            {
                string? dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    OpenFolderInExplorer(dir);
                return;
            }
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{filePath}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _vm.StatusMessage = $"Could not reveal file: {ex.Message}";
        }
    }
}








