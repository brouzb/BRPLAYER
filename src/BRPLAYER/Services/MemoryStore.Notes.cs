using BRPLAYER.Models;
using Microsoft.Data.Sqlite;

namespace BRPLAYER.Services;

public sealed partial class MemoryStore
{
    /// <summary>
    /// Fast, isolated SQLite update for a single video's timestamped notes.
    /// </summary>
    public void SaveMediaNotes(AppMemoryState state, MediaItem item, bool forceSnapshot = false)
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
                del.CommandText = "DELETE FROM media_notes WHERE media_item_id = @mid;";
                del.Parameters.AddWithValue("@mid", item.Id);
                del.ExecuteNonQuery();
            }

            InsertNotesForItem(conn, tx, item);
            UpsertSetting(conn, tx, "last_saved_utc", now.ToString("O"));
            tx.Commit();

            if (forceSnapshot || _snapshots.ShouldWritePeriodicSnapshot(3))
            {
                _snapshots.EnqueueAtomicSnapshot(MemoryDirectory, state, updateDailyBackup: false);
            }
        }
    }

    private static void EnsureNotesTable(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS media_notes (
                id                TEXT PRIMARY KEY,
                media_item_id     TEXT NOT NULL,
                timestamp_seconds REAL NOT NULL,
                text              TEXT NOT NULL,
                created_utc       TEXT NOT NULL,
                updated_utc       TEXT NOT NULL,
                FOREIGN KEY(media_item_id) REFERENCES media_items(id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS idx_notes_media ON media_notes(media_item_id, timestamp_seconds);
            """;
        cmd.ExecuteNonQuery();
    }

    private static void LoadNotesFromSqlite(SqliteConnection conn, AppMemoryState state)
    {
        var itemMap = new Dictionary<string, MediaItem>(StringComparer.Ordinal);
        foreach (var pl in state.Playlists)
        {
            foreach (var it in pl.Items)
            {
                it.Notes ??= new List<VideoNote>();
                it.Notes.Clear();
                itemMap[it.Id] = it;
            }
        }

        if (itemMap.Count == 0) return;

        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, media_item_id, timestamp_seconds, text, created_utc, updated_utc
                FROM media_notes
                ORDER BY timestamp_seconds ASC;
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                string mediaId = reader.GetString(1);
                if (!itemMap.TryGetValue(mediaId, out var mediaItem)) continue;

                mediaItem.Notes.Add(new VideoNote
                {
                    Id = reader.GetString(0),
                    TimestampSeconds = Math.Max(0.0, reader.GetDouble(2)),
                    Text = reader.GetString(3),
                    CreatedUtc = ParseUtc(reader.GetString(4)),
                    UpdatedUtc = ParseUtc(reader.GetString(5))
                });
            }
        }
        catch
        {
            // Table will be created by EnsureNotesTable on next schema init
        }
    }

    private static void SaveAllNotesInternal(SqliteConnection conn, SqliteTransaction tx, AppMemoryState state)
    {
        foreach (var pl in state.Playlists)
        {
            foreach (var item in pl.Items)
                InsertNotesForItem(conn, tx, item);
        }
    }

    private static void InsertNotesForItem(SqliteConnection conn, SqliteTransaction tx, MediaItem item)
    {
        if (item.Notes is null || item.Notes.Count == 0) return;

        foreach (var note in item.Notes)
        {
            if (string.IsNullOrWhiteSpace(note.Text)) continue;

            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT OR REPLACE INTO media_notes (id, media_item_id, timestamp_seconds, text, created_utc, updated_utc)
                VALUES (@id, @mid, @ts, @txt, @created, @updated);
                """;
            cmd.Parameters.AddWithValue("@id", string.IsNullOrEmpty(note.Id) ? Guid.NewGuid().ToString("N") : note.Id);
            cmd.Parameters.AddWithValue("@mid", item.Id);
            cmd.Parameters.AddWithValue("@ts", Math.Max(0.0, note.TimestampSeconds));
            cmd.Parameters.AddWithValue("@txt", note.Text.Trim());
            cmd.Parameters.AddWithValue("@created", note.CreatedUtc.ToString("O"));
            cmd.Parameters.AddWithValue("@updated", note.UpdatedUtc.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }
}
