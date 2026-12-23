using System.Collections.Concurrent;
using BRPLAYER.Helpers;
using BRPLAYER.Models;

namespace BRPLAYER.Services;

public sealed record FolderSyncResult(
    bool Changed,
    int AddedCount,
    int RemovedCount,
    List<MediaItem> AddedItems,
    List<MediaItem> RemovedItems)
{
    public static FolderSyncResult NoChange { get; } = new(false, 0, 0, new List<MediaItem>(), new List<MediaItem>());
}

/// <summary>
/// Watches course SourceFolderPath directories in real time and reconciles added, deleted,
/// renamed, or Recycle-Bin-restored media files back into their exact natural sorted position.
/// Preserves playback progress across renames and recent Recycle Bin restores.
/// </summary>
public sealed class FolderSyncService : IDisposable
{
    private sealed record CachedProgress(double PositionSeconds, double DurationSeconds, bool IsCompleted, DateTime? LastPlayedUtc, List<VideoSegment> Segments, List<VideoNote> Notes);

    private readonly object _sync = new();
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new();
    private readonly Dictionary<string, Timer> _debounceTimers = new();
    private readonly ConcurrentDictionary<string, CachedProgress> _recentRemovedCache = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public event Action<string>? PlaylistFolderChanged;
    public event Action<string, string, string>? PlaylistFileRenamed;

    public void RecordRemovedItem(MediaItem item)
    {
        if (string.IsNullOrWhiteSpace(item.FilePath)) return;
        string key = NormalizePath(item.FilePath);
        if (item.PositionSeconds > 0.5 || item.IsCompleted || item.DurationSeconds > 0.1 || item.Segments.Count > 0 || item.Notes.Count > 0)
        {
            _recentRemovedCache[key] = new CachedProgress(
                item.PositionSeconds,
                item.DurationSeconds,
                item.IsCompleted,
                item.LastPlayedUtc,
                item.Segments.Select(s => s.Clone()).ToList(),
                item.Notes.Select(n => n.Clone()).ToList());
        }
    }

    public void WatchAll(IEnumerable<CoursePlaylist> playlists)
    {
        lock (_sync)
        {
            if (_disposed) return;

            var desired = new Dictionary<string, string>();
            foreach (var pl in playlists)
            {
                if (!string.IsNullOrWhiteSpace(pl.SourceFolderPath) && Directory.Exists(pl.SourceFolderPath))
                    desired[pl.Id] = NormalizePath(pl.SourceFolderPath);
            }

            // Dispose watchers for removed playlists or changed folders
            foreach (string existingId in _watchers.Keys.ToList())
            {
                if (!desired.TryGetValue(existingId, out string? targetPath) ||
                    !string.Equals(NormalizePath(_watchers[existingId].Path), targetPath, StringComparison.OrdinalIgnoreCase))
                {
                    RemoveWatcherUnsafe(existingId);
                }
            }

            // Add watchers for new/active course folders
            foreach (var (playlistId, folderPath) in desired)
            {
                if (_watchers.ContainsKey(playlistId)) continue;
                TryCreateWatcherUnsafe(playlistId, folderPath);
            }
        }
    }

    public List<string>? ScanFolderDiskFiles(string? folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return null;
        return EnumerateFolderMedia(NormalizePath(folderPath));
    }

    public FolderSyncResult ReconcilePlaylist(CoursePlaylist playlist, List<string>? preScannedDiskFiles = null)
    {
        if (string.IsNullOrWhiteSpace(playlist.SourceFolderPath) || !Directory.Exists(playlist.SourceFolderPath))
            return FolderSyncResult.NoChange;

        string rootFolder = NormalizePath(playlist.SourceFolderPath);
        var diskFiles = preScannedDiskFiles ?? EnumerateFolderMedia(rootFolder);
        var diskSet = new HashSet<string>(diskFiles, StringComparer.OrdinalIgnoreCase);

        var existingByPath = new Dictionary<string, MediaItem>(StringComparer.OrdinalIgnoreCase);
        var externalKeepers = new List<MediaItem>();
        var removedItems = new List<MediaItem>();

        foreach (var item in playlist.Items)
        {
            if (string.IsNullOrWhiteSpace(item.FilePath)) continue;
            string full = NormalizePath(item.FilePath);

            if (diskSet.Contains(full))
            {
                existingByPath[full] = item;
            }
            else if (!IsUnderFolder(full, rootFolder) && File.Exists(full))
            {
                // Manually appended file from another folder that still exists on disk
                externalKeepers.Add(item);
            }
            else
            {
                RecordRemovedItem(item);
                removedItems.Add(item);
            }
        }

        var merged = new List<MediaItem>(diskFiles.Count + externalKeepers.Count);
        var addedItems = new List<MediaItem>();

        MediaItem CreateDiscoveredItem(string diskFile)
        {
            var created = new MediaItem
            {
                PlaylistId = playlist.Id,
                FilePath = diskFile,
                Title = Path.GetFileNameWithoutExtension(diskFile)
            };

            if (_recentRemovedCache.TryGetValue(diskFile, out var cached))
            {
                created.PositionSeconds = cached.PositionSeconds;
                created.DurationSeconds = cached.DurationSeconds;
                created.IsCompleted = cached.IsCompleted;
                created.LastPlayedUtc = cached.LastPlayedUtc;
                created.Segments = cached.Segments.Select(s => s.Clone()).ToList();
                created.Notes = cached.Notes.Select(n => n.Clone()).ToList();
            }
            return created;
        }

        if (playlist.HasCustomOrder)
        {
            var keptSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in playlist.Items)
            {
                if (string.IsNullOrWhiteSpace(item.FilePath)) continue;
                string full = NormalizePath(item.FilePath);
                if (diskSet.Contains(full) || (!IsUnderFolder(full, rootFolder) && File.Exists(full)))
                {
                    if (keptSet.Add(full))
                        merged.Add(item);
                }
            }

            foreach (string diskFile in diskFiles)
            {
                if (!keptSet.Add(diskFile)) continue;
                var created = CreateDiscoveredItem(diskFile);
                merged.Add(created);
                addedItems.Add(created);
            }
        }
        else
        {
            foreach (string diskFile in diskFiles)
            {
                if (existingByPath.TryGetValue(diskFile, out var existing))
                {
                    merged.Add(existing);
                }
                else
                {
                    var created = CreateDiscoveredItem(diskFile);
                    merged.Add(created);
                    addedItems.Add(created);
                }
            }

            merged.AddRange(externalKeepers);
        }

        bool orderChanged = merged.Count != playlist.Items.Count;
        if (!orderChanged)
        {
            for (int i = 0; i < merged.Count; i++)
            {
                if (!ReferenceEquals(merged[i], playlist.Items[i]))
                {
                    orderChanged = true;
                    break;
                }
            }
        }

        if (!orderChanged && addedItems.Count == 0 && removedItems.Count == 0)
            return FolderSyncResult.NoChange;

        playlist.Items.Clear();
        playlist.Items.AddRange(merged);
        playlist.ReindexItems();
        playlist.UpdatedUtc = DateTime.UtcNow;

        return new FolderSyncResult(true, addedItems.Count, removedItems.Count, addedItems, removedItems);
    }

    public bool ApplyInPlaceRename(CoursePlaylist playlist, string oldFullPath, string newFullPath)
    {
        if (string.IsNullOrWhiteSpace(oldFullPath) || string.IsNullOrWhiteSpace(newFullPath))
            return false;

        string oldNorm = NormalizePath(oldFullPath);
        string newNorm = NormalizePath(newFullPath);
        if (!MediaFormats.IsSupportedMedia(newNorm)) return false;

        var match = playlist.Items.FirstOrDefault(i =>
            string.Equals(NormalizePath(i.FilePath), oldNorm, StringComparison.OrdinalIgnoreCase));
        if (match is null) return false;

        match.FilePath = newNorm;
        match.Title = Path.GetFileNameWithoutExtension(newNorm);
        playlist.UpdatedUtc = DateTime.UtcNow;
        return true;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;

            foreach (string id in _watchers.Keys.ToList())
                RemoveWatcherUnsafe(id);

            foreach (var timer in _debounceTimers.Values)
                timer.Dispose();
            _debounceTimers.Clear();
        }
    }

    private void TryCreateWatcherUnsafe(string playlistId, string folderPath)
    {
        try
        {
            var watcher = new FileSystemWatcher(folderPath)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.CreationTime,
                InternalBufferSize = 32768
            };

            watcher.Created += (_, e) => OnFsActivity(playlistId, e.FullPath, checkExtension: false);
            watcher.Deleted += (_, e) => OnFsActivity(playlistId, e.FullPath, checkExtension: false);
            watcher.Renamed += (_, e) =>
            {
                if (MediaFormats.IsSupportedMedia(e.OldFullPath) && MediaFormats.IsSupportedMedia(e.FullPath))
                    PlaylistFileRenamed?.Invoke(playlistId, e.OldFullPath, e.FullPath);
                ScheduleSync(playlistId);
            };
            watcher.Error += (_, _) => ScheduleSync(playlistId);

            watcher.EnableRaisingEvents = true;
            _watchers[playlistId] = watcher;
        }
        catch
        {
            // Ignore folders that do not support FileSystemWatcher
        }
    }

    private void OnFsActivity(string playlistId, string fullPath, bool checkExtension)
    {
        if (checkExtension && !MediaFormats.IsSupportedMedia(fullPath))
            return;

        // Ignore temporary download/partial files while still triggering on directories or media
        string ext = Path.GetExtension(fullPath);
        if (!string.IsNullOrEmpty(ext) &&
            !MediaFormats.IsSupportedMedia(fullPath) &&
            !Directory.Exists(fullPath))
        {
            return;
        }

        ScheduleSync(playlistId);
    }

    private void ScheduleSync(string playlistId)
    {
        lock (_sync)
        {
            if (_disposed) return;

            if (_debounceTimers.TryGetValue(playlistId, out var existing))
            {
                existing.Change(550, Timeout.Infinite);
                return;
            }

            var timer = new Timer(_ => PlaylistFolderChanged?.Invoke(playlistId), null, 550, Timeout.Infinite);
            _debounceTimers[playlistId] = timer;
        }
    }

    private void RemoveWatcherUnsafe(string playlistId)
    {
        if (_watchers.TryGetValue(playlistId, out var w))
        {
            try
            {
                w.EnableRaisingEvents = false;
                w.Dispose();
            }
            catch { }
            _watchers.Remove(playlistId);
        }

        if (_debounceTimers.TryGetValue(playlistId, out var t))
        {
            t.Dispose();
            _debounceTimers.Remove(playlistId);
        }
    }

    private static List<string> EnumerateFolderMedia(string rootFolder)
    {
        var files = new List<string>();
        try
        {
            foreach (string file in Directory.EnumerateFiles(rootFolder, "*.*", SearchOption.AllDirectories))
            {
                if (MediaFormats.IsSupportedMedia(file))
                    files.Add(NormalizePath(file));
            }
        }
        catch { }

        files.Sort((a, b) =>
        {
            string relA = Path.GetRelativePath(rootFolder, a);
            string relB = Path.GetRelativePath(rootFolder, b);
            return NaturalSortComparer.Instance.Compare(relA, relB);
        });
        return files;
    }

    private static string NormalizePath(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static bool IsUnderFolder(string filePath, string folderPath)
    {
        string prefix = folderPath + Path.DirectorySeparatorChar;
        return filePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}



