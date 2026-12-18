using System.Text.Json;
using BRPLAYER.Models;

namespace BRPLAYER.Services;

/// <summary>
/// Power-loss-safe atomic JSON snapshots (WriteThrough + atomic move) with
/// non-blocking background writes during playback and synchronous flush on shutdown.
/// </summary>
public sealed class AtomicSnapshotStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly object _fileSync = new();
    private DateTime _lastSnapshotUtc = DateTime.MinValue;
    private Task _pendingWriteTask = Task.CompletedTask;

    public string GetSnapshotPath(string memoryDirectory) =>
        Path.Combine(memoryDirectory, "memory-snapshot.json");

    public string GetBackupsDirectory(string memoryDirectory) =>
        Path.Combine(memoryDirectory, "Backups");

    public bool ShouldWritePeriodicSnapshot(double intervalSeconds) =>
        (DateTime.UtcNow - _lastSnapshotUtc).TotalSeconds >= intervalSeconds;

    public void WriteAtomicSnapshot(string memoryDirectory, AppMemoryState state, bool updateDailyBackup)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(state, JsonOptions);
        WriteAtomicSnapshotBytes(memoryDirectory, bytes, updateDailyBackup);
    }

    /// <summary>
    /// Serializes state quickly in memory (~1ms) and performs disk WriteThrough flush
    /// asynchronously on a serialized background task so the WPF UI thread never stutters.
    /// </summary>
    public void EnqueueAtomicSnapshot(string memoryDirectory, AppMemoryState state, bool updateDailyBackup)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(state, JsonOptions);
        _lastSnapshotUtc = DateTime.UtcNow;

        lock (_fileSync)
        {
            _pendingWriteTask = _pendingWriteTask.ContinueWith(
                _ => WriteAtomicSnapshotBytes(memoryDirectory, bytes, updateDailyBackup),
                TaskScheduler.Default);
        }
    }

    public void FlushPendingWrites(int timeoutMs = 1500)
    {
        Task pending;
        lock (_fileSync) pending = _pendingWriteTask;
        try { pending.Wait(timeoutMs); } catch { }
    }

    private void WriteAtomicSnapshotBytes(string memoryDirectory, byte[] bytes, bool updateDailyBackup)
    {
        lock (_fileSync)
        {
            try
            {
                string snapshotPath = GetSnapshotPath(memoryDirectory);
                string backupsDir = GetBackupsDirectory(memoryDirectory);

                Directory.CreateDirectory(memoryDirectory);
                Directory.CreateDirectory(backupsDir);

                string tempPath = snapshotPath + ".tmp";
                using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }

                File.Move(tempPath, snapshotPath, overwrite: true);
                _lastSnapshotUtc = DateTime.UtcNow;

                if (!updateDailyBackup) return;

                string dailyPath = Path.Combine(backupsDir, $"snapshot-{DateTime.UtcNow:yyyyMMdd}.json");
                File.Copy(snapshotPath, dailyPath, overwrite: true);

                var oldBackups = Directory.EnumerateFiles(backupsDir, "snapshot-*.json")
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .Skip(14);
                foreach (string oldFile in oldBackups)
                {
                    try { File.Delete(oldFile); } catch { }
                }
            }
            catch { }
        }
    }

    public AppMemoryState? TryLoadLatestSnapshot(string memoryDirectory)
    {
        string snapshotPath = GetSnapshotPath(memoryDirectory);
        string backupsDir = GetBackupsDirectory(memoryDirectory);

        var candidates = new List<string> { snapshotPath };
        if (Directory.Exists(backupsDir))
        {
            candidates.AddRange(Directory.EnumerateFiles(backupsDir, "snapshot-*.json")
                .OrderByDescending(File.GetLastWriteTimeUtc));
        }

        foreach (string path in candidates)
        {
            try
            {
                if (!File.Exists(path)) continue;
                var loaded = JsonSerializer.Deserialize<AppMemoryState>(File.ReadAllText(path), JsonOptions);
                if (loaded is not null) return loaded;
            }
            catch { }
        }
        return null;
    }
}
