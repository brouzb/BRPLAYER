using BRPLAYER.ViewModels;

namespace BRPLAYER;

public partial class MainWindow
{
    private void WireFolderSyncEvents()
    {
        _folderSync.PlaylistFileRenamed += (playlistId, oldPath, newPath) =>
        {
            _ = Dispatcher.BeginInvoke(() =>
            {
                var plVm = _vm.Playlists.FirstOrDefault(p => p.Id == playlistId);
                if (plVm is not null && _folderSync.ApplyInPlaceRename(plVm.Model, oldPath, newPath))
                {
                    SyncPlaylistViewAfterFolderChange(plVm);
                    _memoryStore.SaveFullState(_vm.State, forceSnapshot: true);
                }
            });
        };

        _folderSync.PlaylistFolderChanged += playlistId =>
        {
            _ = Dispatcher.BeginInvoke(async () =>
            {
                var plVm = _vm.Playlists.FirstOrDefault(p => p.Id == playlistId);
                if (plVm is not null)
                    await SyncSinglePlaylistFolderAsync(plVm, showStatusWhenUnchanged: false);
            });
        };
    }

    private void RefreshFolderWatchersAndSyncAll(bool showStatusWhenUnchanged)
    {
        _folderSync.WatchAll(_vm.State.Playlists);
        foreach (var plVm in _vm.Playlists.ToList())
            _ = SyncSinglePlaylistFolderAsync(plVm, showStatusWhenUnchanged);
    }

    private async Task SyncSinglePlaylistFolderAsync(PlaylistViewModel plVm, bool showStatusWhenUnchanged)
    {
        string? folderPath = plVm.SourceFolderPath;
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            if (showStatusWhenUnchanged)
                _vm.StatusMessage = $"No linked folder for \"{plVm.Name}\"";
            return;
        }

        var diskFiles = await Task.Run(() => _folderSync.ScanFolderDiskFiles(folderPath));
        if (diskFiles is null) return;

        var result = _folderSync.ReconcilePlaylist(plVm.Model, diskFiles);
        if (!result.Changed)
        {
            if (showStatusWhenUnchanged)
                _vm.StatusMessage = $"Folder up to date: {plVm.Name}";
            return;
        }

        bool activeFileDeleted = _vm.SelectedPlaylist?.Id == plVm.Id &&
                                 _vm.CurrentItem is not null &&
                                 result.RemovedItems.Any(r => r.Id == _vm.CurrentItem.Id);
        if (activeFileDeleted)
        {
            await _engine.StopAndReleaseFileAsync();
            _vm.CurrentItem = null;
            _vm.IsPlaying = false;
            UpdateStageVisualMode();
        }

        SyncPlaylistViewAfterFolderChange(plVm);
        _memoryStore.SaveFullState(_vm.State, forceSnapshot: true);
        _vm.MemoryStatusText = $"Saved {DateTime.Now:HH:mm:ss}";

        var changeParts = new List<string>();
        if (result.AddedCount > 0) changeParts.Add($"+{result.AddedCount} added");
        if (result.RemovedCount > 0) changeParts.Add($"-{result.RemovedCount} removed");
        _vm.StatusMessage = changeParts.Count > 0
            ? $"Synced \"{plVm.Name}\": {string.Join(", ", changeParts)}"
            : $"Synced \"{plVm.Name}\"";

        if (result.AddedCount > 0)
            _ = ProbePlaylistInBackgroundAsync(plVm);
    }

    private void SyncPlaylistViewAfterFolderChange(PlaylistViewModel plVm)
    {
        string? playingId = _vm.SelectedPlaylist?.Id == plVm.Id ? _vm.CurrentItem?.Id : null;
        plVm.SyncItemsFromModel();

        if (!string.IsNullOrEmpty(playingId))
        {
            var reconnected = plVm.Items.FirstOrDefault(i => i.Id == playingId);
            if (reconnected is not null)
                _vm.CurrentItem = reconnected;
        }

        plVm.RefreshMetrics();
        if (_vm.SelectedPlaylist?.Id == plVm.Id)
        {
            if (_vm.SegmentMode == Models.SegmentPlaybackMode.HighlightsOnly &&
                Services.SegmentTimelineService.GetCourseHighlightStats(plVm.Model).TotalHighlightClips == 0)
            {
                _vm.SegmentMode = Models.SegmentPlaybackMode.ApplySkips;
            }
            _vm.RecalculateProgress();
            _vm.RefreshCurrentVideoSegments();
            _vm.NotifySidebarHeaderAndTabBadges();
        }
        RefreshAllSidebarTranscriptBadges();
    }

    private async Task ProbePlaylistInBackgroundAsync(PlaylistViewModel plVm)
    {
        try
        {
            int updated = await _prober.ProbePlaylistDurationsAsync(
                plVm.Model,
                onItemProbed: _ => Dispatcher.BeginInvoke(() =>
                {
                    foreach (var it in plVm.Items) it.RefreshMetrics();
                    plVm.RefreshMetrics();
                    if (_vm.SelectedPlaylist == plVm) { _vm.RecalculateProgress(); _vm.RefreshCurrentVideoSegments(); }
                }),
                ct: _probeCts.Token);

            if (updated > 0)
            {
                _memoryStore.SaveFullState(_vm.State, forceSnapshot: true);
                _ = Dispatcher.BeginInvoke(() =>
                {
                    plVm.RefreshMetrics();
                    if (_vm.SelectedPlaylist == plVm) { _vm.RecalculateProgress(); _vm.RefreshCurrentVideoSegments(); }
                });
            }
        }
        catch (OperationCanceledException) { }
        catch { }
    }
}

