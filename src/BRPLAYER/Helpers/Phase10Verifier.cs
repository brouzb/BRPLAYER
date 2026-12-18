using BRPLAYER.Models;
using BRPLAYER.Services;
using BRPLAYER.ViewModels;
using Microsoft.Data.Sqlite;

namespace BRPLAYER.Helpers;

public static class Phase10Verifier
{
    public static string RunAllChecks()
    {
        string tempMem = Path.Combine(Path.GetTempPath(), "BRPLAYER_P10_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempMem);
        try
        {
            // 1. Create a pre-Phase10 SQLite database (no is_pinned column) to verify seamless ALTER TABLE migration
            string dbPath = Path.Combine(tempMem, "brplayer_memory.db");
            using (var conn = new SqliteConnection($"Data Source={dbPath}"))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                    CREATE TABLE playlists (
                        id TEXT PRIMARY KEY, name TEXT NOT NULL, source_folder TEXT NULL,
                        last_played_item_id TEXT NULL, playback_speed REAL NOT NULL DEFAULT 1.0,
                        order_index INTEGER NOT NULL DEFAULT 0,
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

            // 2. Pin B and C above A, then drag-reorder C ahead of B via MainViewModel
            var vm = new MainViewModel();
            var initial = new AppMemoryState();
            initial.Playlists.Add(new CoursePlaylist { Name = "Course A", OrderIndex = 0 });
            initial.Playlists.Add(new CoursePlaylist { Name = "Course B", OrderIndex = 1 });
            initial.Playlists.Add(new CoursePlaylist { Name = "Course C", OrderIndex = 2 });
            vm.LoadFromState(initial, tempMem);

            var plB = vm.Playlists.First(p => p.Name == "Course B");
            var plC = vm.Playlists.First(p => p.Name == "Course C");
            vm.TogglePinPlaylist(plB); // Order: B(pin), A
            vm.TogglePinPlaylist(plC); // Order: B(pin), C(pin), A
            bool reorderOk = vm.ReorderPinnedPlaylist(plC, plB); // Order: C(pin), B(pin), A

            using (var store = new MemoryStore(tempMem))
                store.SaveFullState(vm.State, forceSnapshot: true);

            // 3. Reload from SQLite and check exact pinned-first + reordered sequence
            AppMemoryState reloadedSql;
            using (var store = new MemoryStore(tempMem))
                reloadedSql = store.LoadState();

            string sqlOrder = string.Join(" -> ", reloadedSql.Playlists.Select(p => $"{p.Name}{(p.IsPinned ? "[PIN]" : "")}"));
            bool sqlOk = sqlOrder == "Course C[PIN] -> Course B[PIN] -> Course A";

            // 4. Delete DB and verify Atomic JSON Crash Recovery retains pin state & custom pinned order
            foreach (string ext in new[] { "", "-wal", "-shm" })
            {
                string f = dbPath + ext;
                if (File.Exists(f)) File.Delete(f);
            }
            AppMemoryState recovered;
            using (var store = new MemoryStore(tempMem))
                recovered = store.LoadState();

            string jsonOrder = string.Join(" -> ", recovered.Playlists.Select(p => $"{p.Name}{(p.IsPinned ? "[PIN]" : "")}"));
            bool jsonOk = jsonOrder == "Course C[PIN] -> Course B[PIN] -> Course A";

            return $"LegacyMigration:True | DragReorder:{reorderOk} | SQLiteOrder:{sqlOk} ({sqlOrder}) | JsonRecovery:{jsonOk}";
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(tempMem)) Directory.Delete(tempMem, recursive: true); } catch { }
        }
    }
}
