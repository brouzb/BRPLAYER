using BRPLAYER.Models;
using Microsoft.Data.Sqlite;

namespace BRPLAYER.Services;

public sealed partial class MemoryStore
{
    /// <summary>
    /// Fast, isolated SQLite update for a single video's Highlights & Skips
    /// without rewriting the entire course library.
    /// </summary>
    public void SaveMediaSegments(AppMemoryState state, MediaItem item, bool forceSnapshot = false)
    {
        lock (_sync)
        {
            DateTime now = DateTime.UtcNow;
            state.LastSavedUtc = now;

            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            using (var del = conn.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = "DELETE FROM media_segments WHERE media_item_id = @mid;";
                del.Parameters.AddWithValue("@mid", item.Id);
                del.ExecuteNonQuery();
            }

            InsertSegmentsForItem(conn, tx, item);
            UpsertSetting(conn, tx, "last_saved_utc", now.ToString("O"));
            tx.Commit();

            if (forceSnapshot || _snapshots.ShouldWritePeriodicSnapshot(3))
            {
                _snapshots.EnqueueAtomicSnapshot(MemoryDirectory, state, updateDailyBackup: false);
            }
        }
    }

    private static void EnsureSegmentsTable(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS media_segments (
                id            TEXT PRIMARY KEY,
                media_item_id TEXT NOT NULL,
                kind          INTEGER NOT NULL,
                start_seconds REAL NOT NULL,
                end_seconds   REAL NOT NULL,
                FOREIGN KEY(media_item_id) REFERENCES media_items(id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS idx_segments_media ON media_segments(media_item_id, start_seconds);
            """;
        cmd.ExecuteNonQuery();
    }

    private static void LoadSegmentsFromSqlite(SqliteConnection conn, AppMemoryState state)
    {
        var itemMap = new Dictionary<string, MediaItem>(StringComparer.Ordinal);
        foreach (var pl in state.Playlists)
        {
            foreach (var it in pl.Items)
            {
                it.Segments ??= new List<VideoSegment>();
                it.Segments.Clear();
                itemMap[it.Id] = it;
            }
        }

        if (itemMap.Count == 0) return;

        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, media_item_id, kind, start_seconds, end_seconds
                FROM media_segments
                ORDER BY start_seconds ASC;
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                string mediaId = reader.GetString(1);
                if (!itemMap.TryGetValue(mediaId, out var mediaItem)) continue;

                int rawKind = reader.GetInt32(2);
                var kind = rawKind == (int)VideoSegmentKind.Skip
                    ? VideoSegmentKind.Skip
                    : VideoSegmentKind.Highlight;

                mediaItem.Segments.Add(new VideoSegment
                {
                    Id = reader.GetString(0),
                    Kind = kind,
                    StartSeconds = reader.GetDouble(3),
                    EndSeconds = reader.GetDouble(4)
                });
            }
        }
        catch
        {
            // Table may not exist yet on an un-migrated read; EnsureSegmentsTable creates it
        }
    }

    private static void SaveAllSegmentsInternal(SqliteConnection conn, SqliteTransaction tx, AppMemoryState state)
    {
        foreach (var pl in state.Playlists)
        {
            foreach (var item in pl.Items)
                InsertSegmentsForItem(conn, tx, item);
        }
    }

    private static void InsertSegmentsForItem(SqliteConnection conn, SqliteTransaction tx, MediaItem item)
    {
        if (item.Segments is null || item.Segments.Count == 0) return;

        foreach (var seg in item.Segments)
        {
            if (seg.DurationSeconds < SegmentTimelineService.MinSegmentLength) continue;

            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT OR REPLACE INTO media_segments (id, media_item_id, kind, start_seconds, end_seconds)
                VALUES (@id, @mid, @kind, @start, @end);
                """;
            cmd.Parameters.AddWithValue("@id", string.IsNullOrEmpty(seg.Id) ? Guid.NewGuid().ToString("N") : seg.Id);
            cmd.Parameters.AddWithValue("@mid", item.Id);
            cmd.Parameters.AddWithValue("@kind", (int)seg.Kind);
            cmd.Parameters.AddWithValue("@start", seg.StartSeconds);
            cmd.Parameters.AddWithValue("@end", seg.EndSeconds);
            cmd.ExecuteNonQuery();
        }
    }
}
