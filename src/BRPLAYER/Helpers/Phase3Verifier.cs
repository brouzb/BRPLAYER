using BRPLAYER.Models;
using BRPLAYER.Services;

namespace BRPLAYER.Helpers;

public static class Phase3Verifier
{
    public static string RunAllChecks()
    {
        string tempMem = Path.Combine(Path.GetTempPath(), "BRPLAYER_TestMem_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            // 1. Natural sort check (Persian + numbers)
            var names = new List<string> { "درس 10.mkv", "درس 2.mp4", "درس 1.mp4" };
            names.Sort(NaturalSortComparer.Instance);
            bool sortOk = names[0] == "درس 1.mp4" && names[1] == "درس 2.mp4" && names[2] == "درس 10.mkv";

            // 2. Build playlist + save to SQLite WAL & Atomic JSON
            var state = new AppMemoryState { Volume = 145, AutoVolumeBoostEnabled = true };
            var course = new CoursePlaylist { Name = "ساختمان داده - دانشگاه" };
            var ep1 = new MediaItem { PlaylistId = course.Id, FilePath = @"D:\Demo\01.mp4", Title = "درس 1", DurationSeconds = 600, PositionSeconds = 600, IsCompleted = true };
            var ep2 = new MediaItem { PlaylistId = course.Id, FilePath = @"D:\Demo\02.mkv", Title = "درس 2", DurationSeconds = 1200, PositionSeconds = 300, IsCompleted = false };
            course.Items.AddRange(new[] { ep1, ep2 });
            course.LastPlayedItemId = ep2.Id;
            state.Playlists.Add(course);
            state.LastActivePlaylistId = course.Id;

            using (var store = new MemoryStore(tempMem))
            {
                store.SaveFullState(state, forceSnapshot: true);
                ep2.UpdatePosition(450, 1200);
                store.SavePlaybackPosition(state, course, ep2, forceSnapshot: true);
                store.CheckpointAndFlush(state);
            }

            // 3. Reload from SQLite WAL and verify math
            AppMemoryState reloadedSqlite;
            using (var store = new MemoryStore(tempMem))
            {
                reloadedSqlite = store.LoadState();
            }
            var plSql = reloadedSqlite.GetLastActivePlaylist();
            var prog = plSql?.CalculateProgress();
            // Course total = 1800s; watched = 600 + 450 = 1050s (58.33%); Video = 450/1200 (37.5%)
            bool sqliteOk = plSql is not null &&
                            plSql.Name == "ساختمان داده - دانشگاه" &&
                            prog is not null &&
                            Math.Abs(prog.VideoWatchedPercent - 37.5) < 0.1 &&
                            Math.Abs(prog.CourseWatchedPercent - 58.33) < 0.1;

            // 4. Simulate catastrophic DB deletion/corruption -> verify Atomic JSON Recovery
            foreach (string ext in new[] { "", "-wal", "-shm" })
            {
                string dbFile = Path.Combine(tempMem, "brplayer_memory.db" + ext);
                if (File.Exists(dbFile)) File.Delete(dbFile);
            }

            AppMemoryState recovered;
            using (var store = new MemoryStore(tempMem))
            {
                recovered = store.LoadState();
            }
            bool recoveryOk = recovered.Playlists.Count == 1 &&
                              recovered.Playlists[0].ResumeItem?.PositionSeconds == 450 &&
                              File.Exists(Path.Combine(tempMem, "brplayer_memory.db"));

            return $"Sort:{sortOk} | SQLiteWAL+Math:{sqliteOk} (Vid:{prog?.VideoWatchedPercentText}, Course:{prog?.CourseWatchedPercentText}) | CrashJSONRecovery:{recoveryOk}";
        }
        finally
        {
            try { if (Directory.Exists(tempMem)) Directory.Delete(tempMem, recursive: true); } catch { }
        }
    }
}
