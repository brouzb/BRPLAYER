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
    private void HandleDroppedPaths(string[] paths)
    {
        if (paths.Length == 1 && File.Exists(paths[0]) && MediaFormats.IsSubtitleFile(paths[0]) && _vm.HasActiveMedia)
        {
            _engine.AddExternalSubtitle(paths[0]);
            _vm.SubtitlesEnabled = true;
            _engine.SetSubtitlesVisible(true);
            _vm.StatusMessage = $"Subtitle loaded: {Path.GetFileName(paths[0])}";
            return;
        }

        var folders = paths.Where(Directory.Exists).ToList();
        var files = paths.Where(p => File.Exists(p) && MediaFormats.IsSupportedMedia(p)).ToList();

        PlaylistViewModel? firstAddedPlaylist = null;

        foreach (string folder in folders)
        {
            var created = _importer.CreatePlaylistFromFolder(folder);
            if (created is null)
            {
                _vm.StatusMessage = $"No supported video/audio files found in \"{Path.GetFileName(folder)}\"";
                continue;
            }
            _sidecarStore.ImportOrMergeSidecar(created, isFreshImport: true);
            var plVm = _vm.AddOrSelectPlaylist(created);
            firstAddedPlaylist ??= plVm;
            _ = ProbePlaylistInBackgroundAsync(plVm);
        }

        if (files.Count > 0)
        {
            if (_vm.SelectedPlaylist is not null && folders.Count == 0)
            {
                int added = _importer.AppendFilesToPlaylist(_vm.SelectedPlaylist.Model, files);
                _vm.SelectedPlaylist.SyncItemsFromModel();
                firstAddedPlaylist = _vm.SelectedPlaylist;
                _ = ProbePlaylistInBackgroundAsync(_vm.SelectedPlaylist);
                _vm.StatusMessage = added > 0 ? $"Added {added} item(s) to {_vm.SelectedPlaylist.Name}" : "Files already in playlist";
            }
            else
            {
                string folderName = Path.GetFileName(Path.GetDirectoryName(files[0]) ?? "") is { Length: > 0 } n ? n : "Dropped Media";
                var created = _importer.CreatePlaylistFromFiles(folderName, files);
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
            HandleDroppedPaths(fileDlg.FileNames);
            return;
        }

        string name = Path.GetFileName(Path.GetDirectoryName(fileDlg.FileNames[0]) ?? "") is { Length: > 0 } n ? n : "New Course";
        var created = _importer.CreatePlaylistFromFiles(name, fileDlg.FileNames);
        if (created is null) return;

        _sidecarStore.ImportOrMergeSidecar(created, isFreshImport: true);
            var plVm = _vm.AddOrSelectPlaylist(created);
        _folderSync.WatchAll(_vm.State.Playlists);
        _memoryStore.SaveFullState(_vm.State, forceSnapshot: true);
        _ = ProbePlaylistInBackgroundAsync(plVm);
        if (plVm.Items.Count > 0) PlayMediaItem(plVm, plVm.Items[0], autoPlay: true);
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

        if (wasPlayingThis)
        {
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
        playlist.SyncItemsFromModel();
        _memoryStore.SaveFullState(_vm.State, forceSnapshot: true);
        _vm.RecalculateProgress();
        _vm.StatusMessage = dlg.Choice == DeleteChoice.MoveToRecycleBin
            ? $"Moved to Recycle Bin: {itemVm.Title}"
            : $"Removed from playlist: {itemVm.Title}";

        if (wasPlayingThis && playlist.Items.Count > 0)
        {
            int nextIdx = Math.Clamp(oldIndex, 0, playlist.Items.Count - 1);
            PlayMediaItem(playlist, playlist.Items[nextIdx], autoPlay: true);
        }
        else if (wasPlayingThis && playlist.Items.Count == 0)
        {
            await StopPlaybackAndResetToIdleAsync(deselectPlaylist: false, statusMessage: _vm.StatusMessage, saveState: false);
        }
        else
        {
            _vm.NotifySidebarHeaderAndTabBadges();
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


