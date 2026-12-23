using System.Globalization;
using BRPLAYER.Models;
using Microsoft.Data.Sqlite;

namespace BRPLAYER.Services;

/// <summary>
/// Crash-proof, power-loss-resilient persistence store combining:
/// 1) SQLite in WAL mode (PRAGMA synchronous=NORMAL) + safe auto-migrations
/// 2) Atomic JSON snapshot via AtomicSnapshotStore + Anti-Wipe protection
/// Segment table operations live cleanly in MemoryStore.Segments.cs.
/// </summary>
public sealed partial class MemoryStore : IDisposable
{
    private readonly object _sync = new();
    private readonly AtomicSnapshotStore _snapshots = new();

    public string MemoryDirectory { get; private set; }
    public string DbPath => Path.Combine(MemoryDirectory, "brplayer_memory.db");
    public string SnapshotPath => _snapshots.GetSnapshotPath(MemoryDirectory);

    public MemoryStore(string? explicitDirectory = null)
    {
        MemoryDirectory = string.IsNullOrWhiteSpace(explicitDirectory)
            ? MemoryPathResolver.ResolveMemoryDirectory()
            : MemoryPathResolver.EnsureStructure(explicitDirectory);

        EnsureDatabaseSchema();
    }

    public AppMemoryState SwitchMemoryDirectory(string newDirectory, bool persistPointer = true)
    {
        lock (_sync)
        {
            _snapshots.FlushPendingWrites();
            CheckpointWalInternal();
            SqliteConnection.ClearAllPools();

            MemoryDirectory = persistPointer
                ? MemoryPathResolver.SaveCustomMemoryDirectory(newDirectory)
                : MemoryPathResolver.EnsureStructure(newDirectory);

            EnsureDatabaseSchema();
            return LoadStateInternal();
        }
    }

    public AppMemoryState LoadState()
    {
        lock (_sync)
        {
            return LoadStateInternal();
        }
    }

    public void SaveFullState(AppMemoryState state, bool forceSnapshot = true, bool allowEmptyOverwrite = false)
    {
        lock (_sync)
        {
            if (!allowEmptyOverwrite && state.Playlists.Count == 0 && HasPersistedPlaylistsOnDisk())
                return;

            state.LastSavedUtc = DateTime.UtcNow;
            SaveToSqliteInternal(state);
            if (forceSnapshot || _snapshots.ShouldWritePeriodicSnapshot(5))
            {
                _snapshots.EnqueueAtomicSnapshot(MemoryDirectory, state, updateDailyBackup: forceSnapshot && state.Playlists.Count > 0);
            }
        }
    }

    public void SavePlaylistSpeed(AppMemoryState state, CoursePlaylist? playlist, bool forceSnapshot = false)
    {
        lock (_sync)
        {
            DateTime now = DateTime.UtcNow;
            state.LastSavedUtc = now;

            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            if (playlist is not null)
            {
                playlist.PlaybackSpeed = CoursePlaylist.NormalizeSpeed(playlist.PlaybackSpeed);
                playlist.UpdatedUtc = now;

                using var cmdPl = conn.CreateCommand();
                cmdPl.Transaction = tx;
                cmdPl.CommandText = """
                    UPDATE playlists
                    SET playback_speed = @spd,
                        updated_utc    = @ts
                    WHERE id = @plId;
                    """;
                cmdPl.Parameters.AddWithValue("@spd", playlist.PlaybackSpeed);
                cmdPl.Parameters.AddWithValue("@ts", now.ToString("O"));
                cmdPl.Parameters.AddWithValue("@plId", playlist.Id);
                cmdPl.ExecuteNonQuery();
            }

            UpsertSetting(conn, tx, "playback_speed", state.PlaybackSpeed.ToString("0.0", CultureInfo.InvariantCulture));
            UpsertSetting(conn, tx, "last_saved_utc", now.ToString("O"));
            tx.Commit();

            if (forceSnapshot || _snapshots.ShouldWritePeriodicSnapshot(3))
            {
                _snapshots.EnqueueAtomicSnapshot(MemoryDirectory, state, updateDailyBackup: false);
            }
        }
    }

    public void SavePlaybackPosition(AppMemoryState state, CoursePlaylist playlist, MediaItem item, bool forceSnapshot = false)
    {
        lock (_sync)
        {
            DateTime now = DateTime.UtcNow;
            state.LastSavedUtc = now;
            state.LastActivePlaylistId = playlist.Id;
            playlist.LastPlayedItemId = item.Id;
            playlist.PlaybackSpeed = CoursePlaylist.NormalizeSpeed(playlist.PlaybackSpeed);
            playlist.UpdatedUtc = now;
            item.LastPlayedUtc = now;

            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            using (var cmdItem = conn.CreateCommand())
            {
                cmdItem.Transaction = tx;
                cmdItem.CommandText = """
                    UPDATE media_items
                    SET position_seconds = @pos,
                        duration_seconds = @dur,
                        is_completed     = @done,
                        last_played_utc  = @ts
                    WHERE id = @id;
                    """;
                cmdItem.Parameters.AddWithValue("@pos", item.PositionSeconds);
                cmdItem.Parameters.AddWithValue("@dur", item.DurationSeconds);
                cmdItem.Parameters.AddWithValue("@done", item.IsCompleted ? 1 : 0);
                cmdItem.Parameters.AddWithValue("@ts", now.ToString("O"));
                cmdItem.Parameters.AddWithValue("@id", item.Id);
                if (cmdItem.ExecuteNonQuery() == 0)
                {
                    tx.Rollback();
                    SaveToSqliteInternal(state);
                    _snapshots.EnqueueAtomicSnapshot(MemoryDirectory, state, updateDailyBackup: false);
                    return;
                }
            }

            using (var cmdPl = conn.CreateCommand())
            {
                cmdPl.Transaction = tx;
                cmdPl.CommandText = """
                    UPDATE playlists
                    SET last_played_item_id = @itemId,
                        playback_speed      = @spd,
                        updated_utc         = @ts
                    WHERE id = @plId;
                    """;
                cmdPl.Parameters.AddWithValue("@itemId", item.Id);
                cmdPl.Parameters.AddWithValue("@spd", playlist.PlaybackSpeed);
                cmdPl.Parameters.AddWithValue("@ts", now.ToString("O"));
                cmdPl.Parameters.AddWithValue("@plId", playlist.Id);
                cmdPl.ExecuteNonQuery();
            }

            UpsertSetting(conn, tx, "last_active_playlist_id", playlist.Id);
            UpsertSetting(conn, tx, "last_saved_utc", now.ToString("O"));
            tx.Commit();

            if (forceSnapshot || _snapshots.ShouldWritePeriodicSnapshot(6))
            {
                _snapshots.EnqueueAtomicSnapshot(MemoryDirectory, state, updateDailyBackup: false);
            }
        }
    }

    public void CheckpointAndFlush(AppMemoryState state, bool allowEmptyOverwrite = false)
    {
        lock (_sync)
        {
            _snapshots.FlushPendingWrites();
            if (allowEmptyOverwrite || state.Playlists.Count > 0 || !HasPersistedPlaylistsOnDisk())
            {
                SaveToSqliteInternal(state);
                _snapshots.WriteAtomicSnapshot(MemoryDirectory, state, updateDailyBackup: state.Playlists.Count > 0);
            }
            CheckpointWalInternal();
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _snapshots.FlushPendingWrites();
            CheckpointWalInternal();
            SqliteConnection.ClearAllPools();
        }
    }

    private bool HasPersistedPlaylistsOnDisk()
    {
        try
        {
            if (File.Exists(DbPath))
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT COUNT(1) FROM playlists;";
                if (Convert.ToInt64(cmd.ExecuteScalar()) > 0)
                    return true;
            }
        }
        catch { }

        try
        {
            var snap = _snapshots.TryLoadLatestSnapshot(MemoryDirectory);
            if (snap is not null && snap.Playlists.Count > 0)
                return true;
        }
        catch { }

        return false;
    }

    private SqliteConnection OpenConnection()
    {
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = DbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Default
        };
        var conn = new SqliteConnection(csb.ToString());
        conn.Open();

        using var pragma = conn.CreateCommand();
        pragma.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;
            PRAGMA busy_timeout = 5000;
            PRAGMA foreign_keys = ON;
            """;
        pragma.ExecuteNonQuery();
        return conn;
    }

    private void EnsureDatabaseSchema()
    {
        try
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS settings (
                    key   TEXT PRIMARY KEY,
                    value TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS playlists (
                    id                  TEXT PRIMARY KEY,
                    name                TEXT NOT NULL,
                    source_folder       TEXT NULL,
                    last_played_item_id TEXT NULL,
                    playback_speed      REAL NOT NULL DEFAULT 1.0,
                    is_pinned           INTEGER NOT NULL DEFAULT 0,
                    order_index         INTEGER NOT NULL DEFAULT 0,
                    created_utc         TEXT NOT NULL,
                    updated_utc         TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS media_items (
                    id               TEXT PRIMARY KEY,
                    playlist_id      TEXT NOT NULL,
                    file_path        TEXT NOT NULL,
                    title            TEXT NOT NULL,
                    duration_seconds REAL NOT NULL DEFAULT 0,
                    position_seconds REAL NOT NULL DEFAULT 0,
                    is_completed     INTEGER NOT NULL DEFAULT 0,
                    order_index      INTEGER NOT NULL DEFAULT 0,
                    last_played_utc  TEXT NULL,
                    FOREIGN KEY(playlist_id) REFERENCES playlists(id) ON DELETE CASCADE
                );
                CREATE INDEX IF NOT EXISTS idx_media_playlist ON media_items(playlist_id, order_index);
                """;
            cmd.ExecuteNonQuery();

            EnsureColumnExists(conn, "playlists", "playback_speed", "REAL NOT NULL DEFAULT 1.0");
            EnsureColumnExists(conn, "playlists", "is_pinned", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumnExists(conn, "playlists", "audio_noise_reduction", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumnExists(conn, "playlists", "audio_eq_preset", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumnExists(conn, "playlists", "audio_pitch_semitones", "REAL NOT NULL DEFAULT 0.0");
            EnsureColumnExists(conn, "playlists", "has_custom_order", "INTEGER NOT NULL DEFAULT 0");
            EnsureSegmentsTable(conn);
            EnsureNotesTable(conn);
        }
        catch
        {
            // Corrupted DB file will be recovered on LoadStateInternal
        }
    }

    private static void EnsureColumnExists(SqliteConnection conn, string tableName, string columnName, string columnDef)
    {
        bool exists = false;
        using (var check = conn.CreateCommand())
        {
            check.CommandText = $"PRAGMA table_info({tableName});";
            using var reader = check.ExecuteReader();
            while (reader.Read())
            {
                if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
                {
                    exists = true;
                    break;
                }
            }
        }

        if (!exists)
        {
            using var alter = conn.CreateCommand();
            alter.CommandText = $"ALTER TABLE {tableName} ADD COLUMN {columnName} {columnDef};";
            alter.ExecuteNonQuery();
        }
    }

    private AppMemoryState LoadStateInternal()
    {
        AppMemoryState? sqliteState = TryLoadFromSqlite();
        AppMemoryState? jsonState = _snapshots.TryLoadLatestSnapshot(MemoryDirectory);

        if (sqliteState is not null && (sqliteState.Playlists.Count > 0 || jsonState is null || jsonState.Playlists.Count == 0))
        {
            if (jsonState is not null && jsonState.LastSavedUtc > sqliteState.LastSavedUtc.AddSeconds(2))
            {
                NormalizeLoadedSpeeds(jsonState);
                SaveToSqliteInternal(jsonState);
                return jsonState;
            }
            NormalizeLoadedSpeeds(sqliteState);
            return sqliteState;
        }

        if (jsonState is not null)
        {
            NormalizeLoadedSpeeds(jsonState);
            RebuildCorruptedDatabaseIfNeeded();
            SaveToSqliteInternal(jsonState);
            return jsonState;
        }

        return new AppMemoryState();
    }

    private static void NormalizeLoadedSpeeds(AppMemoryState state)
    {
        state.PlaybackSpeed = CoursePlaylist.NormalizeSpeed(state.PlaybackSpeed);
        foreach (var pl in state.Playlists)
        {
            pl.PlaybackSpeed = CoursePlaylist.NormalizeSpeed(pl.PlaybackSpeed);
            pl.AudioEqPreset = CoursePlaylist.NormalizeAudioEqPreset(pl.AudioEqPreset);
            pl.AudioPitchSemitones = CoursePlaylist.NormalizePitchSemitones(pl.AudioPitchSemitones);
        }

        state.Playlists = state.Playlists
            .OrderByDescending(p => p.IsPinned)
            .ThenBy(p => p.OrderIndex)
            .ToList();
    }

    private AppMemoryState? TryLoadFromSqlite()
    {
        try
        {
            if (!File.Exists(DbPath)) return null;
            using var conn = OpenConnection();
            var state = new AppMemoryState();

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT key, value FROM settings;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                    ApplySetting(state, reader.GetString(0), reader.GetString(1));
            }

            var playlistMap = new Dictionary<string, CoursePlaylist>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT id, name, source_folder, last_played_item_id, order_index, created_utc, updated_utc, playback_speed, is_pinned, audio_noise_reduction, audio_eq_preset, audio_pitch_semitones, has_custom_order
                    FROM playlists ORDER BY is_pinned DESC, order_index ASC;
                    """;
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var pl = new CoursePlaylist
                    {
                        Id = reader.GetString(0),
                        Name = reader.GetString(1),
                        SourceFolderPath = reader.IsDBNull(2) ? null : reader.GetString(2),
                        LastPlayedItemId = reader.IsDBNull(3) ? null : reader.GetString(3),
                        OrderIndex = reader.GetInt32(4),
                        CreatedUtc = ParseUtc(reader.GetString(5)),
                        UpdatedUtc = ParseUtc(reader.GetString(6)),
                        PlaybackSpeed = reader.IsDBNull(7) ? 1.0 : CoursePlaylist.NormalizeSpeed(reader.GetDouble(7)),
                        IsPinned = !reader.IsDBNull(8) && reader.GetInt32(8) != 0,
                        AudioNoiseReduction = !reader.IsDBNull(9) && reader.GetInt32(9) != 0,
                        AudioEqPreset = reader.IsDBNull(10) ? 0 : CoursePlaylist.NormalizeAudioEqPreset(reader.GetInt32(10)),
                        AudioPitchSemitones = reader.IsDBNull(11) ? 0.0 : CoursePlaylist.NormalizePitchSemitones(reader.GetDouble(11)),
                        HasCustomOrder = !reader.IsDBNull(12) && reader.GetInt32(12) != 0
                    };
                    state.Playlists.Add(pl);
                    playlistMap[pl.Id] = pl;
                }
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT id, playlist_id, file_path, title, duration_seconds, position_seconds, is_completed, order_index, last_played_utc
                    FROM media_items ORDER BY order_index ASC;
                    """;
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    string plId = reader.GetString(1);
                    if (!playlistMap.TryGetValue(plId, out var pl)) continue;

                    pl.Items.Add(new MediaItem
                    {
                        Id = reader.GetString(0),
                        PlaylistId = plId,
                        FilePath = reader.GetString(2),
                        Title = reader.GetString(3),
                        DurationSeconds = reader.GetDouble(4),
                        PositionSeconds = reader.GetDouble(5),
                        IsCompleted = reader.GetInt32(6) != 0,
                        OrderIndex = reader.GetInt32(7),
                        LastPlayedUtc = reader.IsDBNull(8) ? null : ParseUtc(reader.GetString(8))
                    });
                }
            }

            LoadSegmentsFromSqlite(conn, state);
            LoadNotesFromSqlite(conn, state);
            return state;
        }
        catch
        {
            return null;
        }
    }

    private void SaveToSqliteInternal(AppMemoryState state)
    {
        EnsureDatabaseSchema();
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();

        UpsertSetting(conn, tx, "last_active_playlist_id", state.LastActivePlaylistId ?? string.Empty);
        UpsertSetting(conn, tx, "last_saved_utc", state.LastSavedUtc.ToString("O"));
        UpsertSetting(conn, tx, "volume", state.Volume.ToString(CultureInfo.InvariantCulture));
        UpsertSetting(conn, tx, "auto_volume_boost", state.AutoVolumeBoostEnabled ? "1" : "0");
        UpsertSetting(conn, tx, "auto_volume_max_gain", state.AutoVolumeMaxGainPercent.ToString(CultureInfo.InvariantCulture));
        UpsertSetting(conn, tx, "playback_speed", CoursePlaylist.NormalizeSpeed(state.PlaybackSpeed).ToString("0.0", CultureInfo.InvariantCulture));
        UpsertSetting(conn, tx, "subtitles_enabled", state.SubtitlesEnabled ? "1" : "0");

        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM media_notes; DELETE FROM media_segments; DELETE FROM media_items; DELETE FROM playlists;";
            del.ExecuteNonQuery();
        }

        for (int pIdx = 0; pIdx < state.Playlists.Count; pIdx++)
        {
            var pl = state.Playlists[pIdx];
            pl.OrderIndex = pIdx;
            pl.PlaybackSpeed = CoursePlaylist.NormalizeSpeed(pl.PlaybackSpeed);
            pl.ReindexItems();

            using (var cmdPl = conn.CreateCommand())
            {
                cmdPl.Transaction = tx;
                cmdPl.CommandText = """
                    INSERT INTO playlists (id, name, source_folder, last_played_item_id, playback_speed, is_pinned, audio_noise_reduction, audio_eq_preset, audio_pitch_semitones, has_custom_order, order_index, created_utc, updated_utc)
                    VALUES (@id, @name, @src, @lastItem, @spd, @pin, @anr, @aeq, @apitch, @hco, @ord, @created, @updated);
                    """;
                cmdPl.Parameters.AddWithValue("@id", pl.Id);
                cmdPl.Parameters.AddWithValue("@name", pl.Name);
                cmdPl.Parameters.AddWithValue("@src", (object?)pl.SourceFolderPath ?? DBNull.Value);
                cmdPl.Parameters.AddWithValue("@lastItem", (object?)pl.LastPlayedItemId ?? DBNull.Value);
                cmdPl.Parameters.AddWithValue("@spd", pl.PlaybackSpeed);
                cmdPl.Parameters.AddWithValue("@pin", pl.IsPinned ? 1 : 0);
                cmdPl.Parameters.AddWithValue("@anr", pl.AudioNoiseReduction ? 1 : 0);
                cmdPl.Parameters.AddWithValue("@aeq", CoursePlaylist.NormalizeAudioEqPreset(pl.AudioEqPreset));
                cmdPl.Parameters.AddWithValue("@apitch", CoursePlaylist.NormalizePitchSemitones(pl.AudioPitchSemitones));
                cmdPl.Parameters.AddWithValue("@hco", pl.HasCustomOrder ? 1 : 0);
                cmdPl.Parameters.AddWithValue("@ord", pl.OrderIndex);
                cmdPl.Parameters.AddWithValue("@created", pl.CreatedUtc.ToString("O"));
                cmdPl.Parameters.AddWithValue("@updated", pl.UpdatedUtc.ToString("O"));
                cmdPl.ExecuteNonQuery();
            }

            foreach (var item in pl.Items)
            {
                using var cmdItem = conn.CreateCommand();
                cmdItem.Transaction = tx;
                cmdItem.CommandText = """
                    INSERT INTO media_items (id, playlist_id, file_path, title, duration_seconds, position_seconds, is_completed, order_index, last_played_utc)
                    VALUES (@id, @plId, @path, @title, @dur, @pos, @done, @ord, @lastUtc);
                    """;
                cmdItem.Parameters.AddWithValue("@id", item.Id);
                cmdItem.Parameters.AddWithValue("@plId", pl.Id);
                cmdItem.Parameters.AddWithValue("@path", item.FilePath);
                cmdItem.Parameters.AddWithValue("@title", item.Title);
                cmdItem.Parameters.AddWithValue("@dur", item.DurationSeconds);
                cmdItem.Parameters.AddWithValue("@pos", item.PositionSeconds);
                cmdItem.Parameters.AddWithValue("@done", item.IsCompleted ? 1 : 0);
                cmdItem.Parameters.AddWithValue("@ord", item.OrderIndex);
                cmdItem.Parameters.AddWithValue("@lastUtc", item.LastPlayedUtc.HasValue ? item.LastPlayedUtc.Value.ToString("O") : DBNull.Value);
                cmdItem.ExecuteNonQuery();
            }
        }

        SaveAllSegmentsInternal(conn, tx, state);
        SaveAllNotesInternal(conn, tx, state);
        tx.Commit();
    }

    private void CheckpointWalInternal()
    {
        try
        {
            if (!File.Exists(DbPath)) return;
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            cmd.ExecuteNonQuery();
        }
        catch { }
    }

    private void RebuildCorruptedDatabaseIfNeeded()
    {
        try
        {
            SqliteConnection.ClearAllPools();
            foreach (string ext in new[] { "", "-wal", "-shm" })
            {
                string f = DbPath + ext;
                if (File.Exists(f)) File.Delete(f);
            }
        }
        catch { }
        EnsureDatabaseSchema();
    }

    private static void UpsertSetting(SqliteConnection conn, SqliteTransaction tx, string key, string value)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO settings (key, value) VALUES (@k, @v)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        cmd.Parameters.AddWithValue("@k", key);
        cmd.Parameters.AddWithValue("@v", value);
        cmd.ExecuteNonQuery();
    }

    private static void ApplySetting(AppMemoryState state, string key, string val)
    {
        switch (key)
        {
            case "last_active_playlist_id":
                state.LastActivePlaylistId = string.IsNullOrEmpty(val) ? null : val;
                break;
            case "last_saved_utc":
                state.LastSavedUtc = ParseUtc(val);
                break;
            case "volume" when double.TryParse(val, CultureInfo.InvariantCulture, out double vol):
                state.Volume = Math.Clamp(vol, 0.0, 250.0);
                break;
            case "auto_volume_boost":
                state.AutoVolumeBoostEnabled = val != "0";
                break;
            case "auto_volume_max_gain" when double.TryParse(val, CultureInfo.InvariantCulture, out double gain):
                state.AutoVolumeMaxGainPercent = Math.Clamp(gain, 100.0, 250.0);
                break;
            case "playback_speed" when double.TryParse(val, CultureInfo.InvariantCulture, out double spd):
                state.PlaybackSpeed = CoursePlaylist.NormalizeSpeed(spd);
                break;
            case "subtitles_enabled":
                state.SubtitlesEnabled = val != "0";
                break;
        }
    }

    private static DateTime ParseUtc(string raw) =>
        DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt)
            ? dt
            : DateTime.UtcNow;
}


