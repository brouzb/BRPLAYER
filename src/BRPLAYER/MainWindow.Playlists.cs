using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BRPLAYER.Controls;
using BRPLAYER.Helpers;
using BRPLAYER.ViewModels;
using Microsoft.Win32;

namespace BRPLAYER;

public partial class MainWindow
{
    private Point _playlistDragStart;
    private PlaylistViewModel? _dragCandidatePlaylist;
    private bool _suppressNextPlaylistClick;

    // --------------------------------------------------------------------------
    // Import, Drag & Drop and Playlist Selection
    // --------------------------------------------------------------------------
    private void HandleExternalDrop(string[] paths, Point? dropWindowPoint)
    {
        HideAllExternalDropOverlays();
        bool onEpisodes = IsPointOverEpisodesZone(dropWindowPoint);
        HandleDroppedPaths(paths, droppedOnEpisodes: onEpisodes, appendToSelectedWithoutPrompt: false);
    }

    private void HandleDroppedPaths(string[] paths, bool droppedOnEpisodes = false, bool appendToSelectedWithoutPrompt = false)
    {
        if (paths.Length == 1 && File.Exists(paths[0]) && MediaFormats.IsSubtitleFile(paths[0]) && _vm.HasActiveMedia)
        {
            _engine.AddExternalSubtitle(paths[0]);
            _vm.SubtitlesEnabled = true;
            _engine.SetSubtitlesVisible(true);
            _vm.StatusMessage = $"Subtitle loaded: {Path.GetFileName(paths[0])}";
            return;
        }

        // Case 1: Dropped directly onto Episodes zone OR explicitly appending via '+ Add -> Add files to active playlist'
        if ((droppedOnEpisodes || appendToSelectedWithoutPrompt) && _vm.SelectedPlaylist is not null)
        {
            var collected = _importer.CollectMediaFiles(paths);
            if (collected.Count == 0)
            {
                _vm.StatusMessage = "No supported video/audio files found to add";
                return;
            }

            // Sort standalone dropped files naturally while keeping folder scans in natural order
            if (paths.All(File.Exists))
                collected.Sort(NaturalSortComparer.Instance);

            var targetPl = _vm.SelectedPlaylist;
            int added = _importer.AppendFilesToPlaylist(targetPl.Model, collected);
            if (added > 0)
            {
                targetPl.Model.HasCustomOrder = true;
                targetPl.SyncItemsFromModel();
                _folderSync.WatchAll(_vm.State.Playlists);
                _memoryStore.SaveFullState(_vm.State, forceSnapshot: true);
                _vm.RecalculateProgress();
                _vm.RefreshCurrentVideoSegments();
                _vm.NotifySidebarHeaderAndTabBadges();
                RefreshAllSidebarTranscriptBadges();
                _ = ProbePlaylistInBackgroundAsync(targetPl);
                _vm.StatusMessage = $"Added {added} lesson(s) to end of \"{targetPl.Name}\"";

                if (!_vm.HasActiveMedia)
                {
                    var firstNew = targetPl.Items.FirstOrDefault(i =>
                        string.Equals(i.FilePath, Path.GetFullPath(collected[0]), StringComparison.OrdinalIgnoreCase));
                    if (firstNew is not null)
                        PlayMediaItem(targetPl, firstNew, autoPlay: true);
                }
            }
            else
            {
                _vm.StatusMessage = $"All dropped file(s) are already in \"{targetPl.Name}\"";
            }
            return;
        }

        var folders = paths.Where(Directory.Exists).ToList();
        var files = paths.Where(p => File.Exists(p) && MediaFormats.IsSupportedMedia(p)).ToList();

        PlaylistViewModel? firstAddedPlaylist = null;

        foreach (string folder in folders)
        {
            string fullFolder = Path.GetFullPath(folder);
            var alreadyExists = _vm.Playlists.FirstOrDefault(p =>
                !string.IsNullOrEmpty(p.SourceFolderPath) &&
                string.Equals(p.SourceFolderPath, fullFolder, StringComparison.OrdinalIgnoreCase));
            if (alreadyExists is not null)
            {
                _vm.SelectedPlaylist = alreadyExists;
                firstAddedPlaylist ??= alreadyExists;
                continue;
            }

            var created = _importer.CreatePlaylistFromFolder(folder);
            if (created is null)
            {
                _vm.StatusMessage = $"No supported video/audio files found in \"{Path.GetFileName(folder)}\"";
                continue;
            }

            Activate();
            var folderNameDlg = new RenameCourseDialog(
                currentName: created.Name,
                dialogTitle: "Name Your New Course",
                subtitle: $"Choose a display name for this {created.Items.Count}-lesson course inside BRPLAYER (your folder on disk stays untouched).",
                confirmButtonText: "Create Course")
            { Owner = this };

            if (folderNameDlg.ShowDialog() != true || string.IsNullOrWhiteSpace(folderNameDlg.NewCourseName))
                continue;

            created.Name = folderNameDlg.NewCourseName;
            _sidecarStore.ImportOrMergeSidecar(created, isFreshImport: true);
            var plVm = _vm.AddOrSelectPlaylist(created);
            firstAddedPlaylist ??= plVm;
            _ = ProbePlaylistInBackgroundAsync(plVm);
        }

        // Single or multiple media files dropped outside Episodes -> ONE new course + immediate Course Name dialog
        if (files.Count > 0)
        {
            string suggestedName = files.Count == 1
                ? Path.GetFileNameWithoutExtension(files[0])
                : (Path.GetFileName(Path.GetDirectoryName(files[0]) ?? "") is { Length: > 0 } dirName
                    ? dirName
                    : Path.GetFileNameWithoutExtension(files[0]));

            string subtitle = files.Count == 1
                ? "Choose a display name for this course inside BRPLAYER (your original file on disk stays untouched)."
                : $"Choose a display name for this {files.Count}-lesson course inside BRPLAYER (your original files on disk stay untouched).";

            Activate();
            var nameDlg = new RenameCourseDialog(
                currentName: suggestedName,
                dialogTitle: "Name Your New Course",
                subtitle: subtitle,
                confirmButtonText: "Create Course")
            { Owner = this };

            if (nameDlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(nameDlg.NewCourseName))
            {
                var created = _importer.CreatePlaylistFromFiles(nameDlg.NewCourseName, files);
                if (created is not null)
                {
                    _sidecarStore.ImportOrMergeSidecar(created, isFreshImport: true);
                    var plVm = _vm.AddOrSelectPlaylist(created);
                    firstAddedPlaylist ??= plVm;
                    _ = ProbePlaylistInBackgroundAsync(plVm);
                }
            }
        }

        if (firstAddedPlaylist is not null)
        {
            _folderSync.WatchAll(_vm.State.Playlists);
            _memoryStore.SaveFullState(_vm.State, forceSnapshot: true);
            _vm.RecalculateProgress();
            _vm.RefreshCurrentVideoSegments();
            _vm.NotifySidebarHeaderAndTabBadges();
            RefreshAllSidebarTranscriptBadges();

            var target = files.Count > 0
                ? firstAddedPlaylist.Items.FirstOrDefault(i => string.Equals(i.FilePath, Path.GetFullPath(files[0]), StringComparison.OrdinalIgnoreCase))
                : firstAddedPlaylist.Items.FirstOrDefault(i => i.Id == firstAddedPlaylist.Model.ResumeItem?.Id);

            if (target is not null)
                PlayMediaItem(firstAddedPlaylist, target, autoPlay: true);
        }
    }

    private void AddToPlaylist_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new AddPlaylistDialog(_vm.SelectedPlaylist?.Name) { Owner = this };
        if (dlg.ShowDialog() != true) return;

        switch (dlg.SelectedAction)
        {
            case AddPlaylistAction.AddFolderAsNewPlaylist:
                var folderDlg = new OpenFolderDialog { Title = "Select Course Folder" };
                if (folderDlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(folderDlg.FolderName))
                    HandleDroppedPaths(new[] { folderDlg.FolderName });
                break;

            case AddPlaylistAction.AddFilesToActivePlaylist:
                PickAndImportFiles(createNewPlaylist: false);
                break;

            case AddPlaylistAction.CreatePlaylistFromFiles:
                PickAndImportFiles(createNewPlaylist: true);
                break;
        }
    }

    private void PickAndImportFiles(bool createNewPlaylist)
    {
        var fileDlg = new OpenFileDialog
        {
            Title = "Select Video or Audio Files",
            Multiselect = true,
            Filter = "Media Files|*.mp4;*.mkv;*.avi;*.mpeg;*.mpg;*.m4v;*.mov;*.webm;*.wmv;*.mp3;*.wav;*.flac;*.m4a|All Files|*.*"
        };
        if (fileDlg.ShowDialog(this) != true || fileDlg.FileNames.Length == 0) return;

        if (!createNewPlaylist && _vm.SelectedPlaylist is not null)
        {
            HandleDroppedPaths(fileDlg.FileNames, droppedOnEpisodes: false, appendToSelectedWithoutPrompt: true);
            return;
        }

        HandleDroppedPaths(fileDlg.FileNames, droppedOnEpisodes: false, appendToSelectedWithoutPrompt: false);
    }

    private void PlaylistFolderCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (_suppressNextPlaylistClick)
        {
            _suppressNextPlaylistClick = false;
            return;
        }
        if (e.OriginalSource is DependencyObject dep && IsInsideButton(dep)) return;
        if (sender is FrameworkElement { DataContext: PlaylistViewModel plVm })
        {
            _vm.SelectedPlaylist = plVm;
            var resumeModel = plVm.Model.ResumeItem;
            var target = resumeModel is not null
                ? plVm.Items.FirstOrDefault(i => i.Id == resumeModel.Id)
                : plVm.Items.FirstOrDefault();

            if (target is not null)
                PlayMediaItem(plVm, target, autoPlay: true);
        }
    }

    private void EpisodeRow_Click(object sender, MouseButtonEventArgs e)
    {
        if (_suppressNextEpisodeClick)
        {
            _suppressNextEpisodeClick = false;
            return;
        }
        if (e.OriginalSource is DependencyObject dep && IsInsideButton(dep)) return;
        if (sender is FrameworkElement { DataContext: MediaItemViewModel itemVm } && _vm.SelectedPlaylist is not null)
            PlayMediaItem(_vm.SelectedPlaylist, itemVm, autoPlay: true);
    }

    private static bool IsInsideButton(DependencyObject? dep)
    {
        while (dep is not null)
        {
            if (dep is Button) return true;
            dep = VisualTreeHelper.GetParent(dep);
        }
        return false;
    }

    // --------------------------------------------------------------------------
    // Safe Delete (Preserves Progress + Segments Cache for Recycle Bin Restore)
    // --------------------------------------------------------------------------
    private async void DeleteCurrentMedia_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.SelectedPlaylist is not null && _vm.CurrentItem is not null)
            await DeleteEpisodeAsync(_vm.SelectedPlaylist, _vm.CurrentItem);
    }

    private async void DeleteEpisode_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { Tag: MediaItemViewModel itemVm } && _vm.SelectedPlaylist is not null)
            await DeleteEpisodeAsync(_vm.SelectedPlaylist, itemVm);
    }

    private async Task DeleteEpisodeAsync(PlaylistViewModel playlist, MediaItemViewModel itemVm)
    {
        var dlg = new DeleteConfirmDialog(
            title: "Delete Media File",
            targetName: itemVm.Title,
            description: "Remove this lesson only from BRPLAYER, or safely move the file to the Windows Recycle Bin (restoring it from Recycle Bin will automatically add it back to this course).",
            allowDiskDelete: itemVm.Model.ExistsOnDisk)
        { Owner = this };

        if (dlg.ShowDialog() != true || dlg.Choice == DeleteChoice.Cancel) return;

        bool wasPlayingThis = _vm.CurrentItem?.Id == itemVm.Id;
        int oldIndex = playlist.Items.IndexOf(itemVm);

        // Close any open modeless note editor & clear orphaned undo banner targeting the deleted lesson
        try { _activeModelessNoteEditor?.Close(); } catch { }
        _activeModelessNoteEditor = null;

        if (_pendingUndoSegments?.MediaItemId == itemVm.Id)
        {
            _pendingUndoSegments = null;
            _undoBannerTimer?.Stop();
            _vm.UndoSegmentBannerText = string.Empty;
        }

        if (_transcriptService?.IsBusy == true &&
            (wasPlayingThis || string.Equals(_activeBatchMediaPath, itemVm.FilePath, StringComparison.OrdinalIgnoreCase)))
        {
            _transcriptService.CancelCurrent();
        }

        if (wasPlayingThis)
        {
            CancelMouseMarking();
            await _engine.StopAndReleaseFileAsync();
            _vm.CurrentItem = null;
            _vm.IsPlaying = false;
            UpdateStageVisualMode();
        }

        if (dlg.Choice == DeleteChoice.MoveToRecycleBin)
        {
            _folderSync.RecordRemovedItem(itemVm.Model);
            var res = await _deleter.MoveToRecycleBinAsync(
                itemVm.FilePath,
                releaseLockCallback: wasPlayingThis ? () => _engine.StopAndReleaseFileAsync() : null);

            if (!res.Success)
            {
                _vm.StatusMessage = res.Message;
                return;
            }
        }

        playlist.Model.Items.Remove(itemVm.Model);
        if (playlist.Model.LastPlayedItemId == itemVm.Id)
        {
            playlist.Model.LastPlayedItemId = playlist.Model.Items.Count > 0
                ? playlist.Model.Items[Math.Clamp(oldIndex, 0, playlist.Model.Items.Count - 1)].Id
                : null;
        }

        playlist.SyncItemsFromModel();

        // Exit Highlights-Only mode cleanly if the deleted episode held the course's last highlight
        if (_vm.SelectedPlaylist?.Id == playlist.Id &&
            _vm.SegmentMode == Models.SegmentPlaybackMode.HighlightsOnly &&
            Services.SegmentTimelineService.GetCourseHighlightStats(playlist.Model).TotalHighlightClips == 0)
        {
            _vm.SegmentMode = Models.SegmentPlaybackMode.ApplySkips;
        }

        _sidecarStore.EnqueueSaveCourseSidecar(playlist.Model);
        _memoryStore.SaveFullState(_vm.State, forceSnapshot: true);
        _vm.RecalculateProgress();
        _vm.RefreshCurrentVideoSegments();
        _vm.NotifySidebarHeaderAndTabBadges();
        RefreshAllSidebarTranscriptBadges();

        string deletedMsg = dlg.Choice == DeleteChoice.MoveToRecycleBin
            ? $"Moved to Recycle Bin: {itemVm.Title}"
            : $"Removed from playlist: {itemVm.Title}";
        _vm.StatusMessage = deletedMsg;

        if (wasPlayingThis && playlist.Items.Count > 0)
        {
            int nextIdx = Math.Clamp(oldIndex, 0, playlist.Items.Count - 1);
            PlayMediaItem(playlist, playlist.Items[nextIdx], autoPlay: true);
            _vm.StatusMessage = deletedMsg;
        }
        else if (wasPlayingThis && playlist.Items.Count == 0)
        {
            await StopPlaybackAndResetToIdleAsync(deselectPlaylist: false, statusMessage: deletedMsg, saveState: false);
        }
    }

    private async void DeletePlaylist_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { Tag: PlaylistViewModel plVm })
            await DeletePlaylistAsync(plVm);
    }

    private async Task DeletePlaylistAsync(PlaylistViewModel plVm)
    {
        bool hasFolderOnDisk = !string.IsNullOrWhiteSpace(plVm.SourceFolderPath) && Directory.Exists(plVm.SourceFolderPath);
        var dlg = new DeleteConfirmDialog(
            title: "Delete Course Playlist",
            targetName: plVm.Name,
            description: hasFolderOnDisk
                ? $"Remove \"{plVm.Name}\" from BRPLAYER only, or also move the source folder ({plVm.SourceFolderPath}) to the Windows Recycle Bin?"
                : $"Remove \"{plVm.Name}\" and its progress history from BRPLAYER?",
            allowDiskDelete: hasFolderOnDisk)
        { Owner = this };

        if (dlg.ShowDialog() != true || dlg.Choice == DeleteChoice.Cancel) return;

        bool isActive = _vm.SelectedPlaylist?.Id == plVm.Id;
        if (isActive)
        {
            if (_vm.IsTranscribing)
                TranscribeVideoButton_Click(this, new RoutedEventArgs());
            await _engine.StopAndReleaseFileAsync();
        }

        if (dlg.Choice == DeleteChoice.MoveToRecycleBin && !string.IsNullOrWhiteSpace(plVm.SourceFolderPath))
        {
            var res = await _deleter.MoveToRecycleBinAsync(
                plVm.SourceFolderPath,
                releaseLockCallback: () => _engine.StopAndReleaseFileAsync());
            if (!res.Success)
            {
                _vm.StatusMessage = res.Message;
                return;
            }
        }

        _vm.State.Playlists.Remove(plVm.Model);
        _vm.Playlists.Remove(plVm);
        _folderSync.WatchAll(_vm.State.Playlists);

        if (isActive || _vm.Playlists.Count == 0)
        {
            await StopPlaybackAndResetToIdleAsync(deselectPlaylist: true, statusMessage: $"Deleted playlist: {plVm.Name}", saveState: false);
        }
        else
        {
            _vm.NotifySidebarHeaderAndTabBadges();
            _vm.StatusMessage = $"Deleted playlist: {plVm.Name}";
        }

        _memoryStore.SaveFullState(_vm.State, forceSnapshot: true, allowEmptyOverwrite: true);
    }

    // --------------------------------------------------------------------------
    // Pin Toggle & Drag-to-Reorder Pinned Courses
    // --------------------------------------------------------------------------
    private void TogglePinPlaylist_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { Tag: PlaylistViewModel plVm })
            TogglePinForPlaylist(plVm);
    }

    private void TogglePinForPlaylist(PlaylistViewModel plVm)
    {
        _vm.TogglePinPlaylist(plVm);
        _memoryStore.SaveFullState(_vm.State, forceSnapshot: true);
        _vm.MemoryStatusText = $"Saved {DateTime.Now:HH:mm:ss}";
        _vm.StatusMessage = plVm.IsPinned
            ? $"Pinned to top (drag to reorder): {plVm.Name}"
            : $"Unpinned: {plVm.Name}";
    }

    private void PlaylistFolderCard_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragCandidatePlaylist = null;
        if (e.OriginalSource is DependencyObject dep && IsInsideButton(dep)) return;
        if (sender is FrameworkElement { DataContext: PlaylistViewModel plVm } && plVm.IsPinned)
        {
            _playlistDragStart = e.GetPosition(null);
            _dragCandidatePlaylist = plVm;
        }
    }

    private void PlaylistFolderCard_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragCandidatePlaylist is null)
            return;

        Point current = e.GetPosition(null);
        Vector diff = _playlistDragStart - current;
        if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        var dragged = _dragCandidatePlaylist;
        _dragCandidatePlaylist = null;
        _suppressNextPlaylistClick = true;

        try
        {
            var data = new DataObject(DragDropHelper.InternalPlaylistFormat, dragged);
            DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Move);
        }
        finally
        {
            foreach (var p in _vm.Playlists) p.IsDropTarget = false;
            _suppressNextPlaylistClick = false;
        }
    }

    private void PlaylistFolderCard_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DragDropHelper.InternalPlaylistFormat))
            return;

        if (sender is FrameworkElement { DataContext: PlaylistViewModel target } &&
            e.Data.GetData(DragDropHelper.InternalPlaylistFormat) is PlaylistViewModel dragged &&
            target.IsPinned && !ReferenceEquals(dragged, target))
        {
            e.Effects = DragDropEffects.Move;
            target.IsDropTarget = true;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void PlaylistFolderCard_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PlaylistViewModel target })
            target.IsDropTarget = false;
    }

    private void PlaylistFolderCard_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DragDropHelper.InternalPlaylistFormat))
            return;

        e.Handled = true;
        if (sender is FrameworkElement { DataContext: PlaylistViewModel target })
        {
            target.IsDropTarget = false;
            if (e.Data.GetData(DragDropHelper.InternalPlaylistFormat) is PlaylistViewModel dragged &&
                _vm.ReorderPinnedPlaylist(dragged, target))
            {
                _memoryStore.SaveFullState(_vm.State, forceSnapshot: true);
                _vm.MemoryStatusText = $"Saved {DateTime.Now:HH:mm:ss}";
                _vm.StatusMessage = $"Reordered pinned course: {dragged.Name}";
            }
        }
    }
}


