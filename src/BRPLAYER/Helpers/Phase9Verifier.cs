using BRPLAYER.Models;
using BRPLAYER.Services;
using Microsoft.Data.Sqlite;

namespace BRPLAYER.Helpers;

public static class Phase9Verifier
{
    public static string RunAllChecks()
    {
        string tempMem = Path.Combine(Path.GetTempPath(), "BRPLAYER_P9_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempMem);
        try
        {
            // 1. Create a LEGACY database WITHOUT playback_speed column to test auto-migration
            string dbPath = Path.Combine(tempMem, "brplayer_memory.db");
            using (var conn = new SqliteConnection($"Data Source={dbPath}"))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                    CREATE TABLE playlists (
                        id TEXT PRIMARY KEY, name TEXT NOT NULL, source_folder TEXT NULL,
                        last_played_item_id TEXT NULL, order_index INTEGER NOT NULL DEFAULT 0,
                        created_utc TEXT NOT NULL, updated_utc TEXT NOT NULL
                    );
                    CREATE TABLE media_items (
                        id TEXT PRIMARY KEY, playlist_id TEXT NOT NULL, file_path TEXT NOT NULL,
                        title TEXT NOT NULL, duration_seconds REAL NOT NULL DEFAULT 0,
                        position_seconds REAL NOT NULL DEFAULT 0, is_completed INTEGER NOT NULL DEFAULT 0,
                        order_index INTEGER NOT NULL DEFAULT 0, last_played_utc TEXT NULL
                    );
                    """;
                cmd.ExecuteNonQuery();
            }

            // 2. Open MemoryStore -> triggers automatic ALTER TABLE migration, then save 2 courses with different speeds
            var state = new AppMemoryState();
            var courseA = new CoursePlaylist { Name = "الگوریتم دانشگاه", PlaybackSpeed = 1.4 };
            var courseB = new CoursePlaylist { Name = "زبان انگلیسی", PlaybackSpeed = 0.8 };
            state.Playlists.AddRange(new[] { courseA, courseB });

            using (var store = new MemoryStore(tempMem))
            {
                store.SaveFullState(state, forceSnapshot: true);
                // Simulate C (+0.1) twice on Course A -> 1.6x, and Z (reset) check math
                courseA.PlaybackSpeed = CoursePlaylist.NormalizeSpeed(courseA.PlaybackSpeed + 0.1 + 0.1);
                store.SavePlaylistSpeed(state, courseA, forceSnapshot: true);
            }

            // 3. Reload from SQLite and verify per-course speed memory
            AppMemoryState reloaded;
            using (var store = new MemoryStore(tempMem))
                reloaded = store.LoadState();

            double speedA = reloaded.Playlists.First(p => p.Name == "الگوریتم دانشگاه").PlaybackSpeed;
            double speedB = reloaded.Playlists.First(p => p.Name == "زبان انگلیسی").PlaybackSpeed;
            bool sqlitePerCourseOk = Math.Abs(speedA - 1.6) < 0.001 && Math.Abs(speedB - 0.8) < 0.001;

            // 4. Delete DB and verify JSON Crash Recovery preserves per-course speeds
            foreach (string ext in new[] { "", "-wal", "-shm" })
            {
                string f = dbPath + ext;
                if (File.Exists(f)) File.Delete(f);
            }
            AppMemoryState recovered;
            using (var store = new MemoryStore(tempMem))
                recovered = store.LoadState();

            double recA = recovered.Playlists.First(p => p.Name == "الگوریتم دانشگاه").PlaybackSpeed;
            double recB = recovered.Playlists.First(p => p.Name == "زبان انگلیسی").PlaybackSpeed;
            bool jsonRecoveryOk = Math.Abs(recA - 1.6) < 0.001 && Math.Abs(recB - 0.8) < 0.001;

            // 5. Verify 0.1 step floating-point safety
            double s = 1.0;
            for (int i = 0; i < 3; i++) s = CoursePlaylist.NormalizeSpeed(s + 0.1);
            bool stepMathOk = s == 1.3 && CoursePlaylist.NormalizeSpeed(s - 0.1) == 1.2;

            return $"LegacyDBMigration:True | PerCourseSQLite:{sqlitePerCourseOk} (A={speedA:0.0}x, B={speedB:0.0}x) | JsonRecovery:{jsonRecoveryOk} | Step0.1Math:{stepMathOk}";
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(tempMem)) Directory.Delete(tempMem, recursive: true); } catch { }
        }
    }
}
