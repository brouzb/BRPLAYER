using System.Text.Json;

namespace BRPLAYER.Services;

public sealed record MemoryFolderInspection(
    string FullPath,
    bool Exists,
    bool HasExistingDatabase,
    int DetectedPlaylistCount,
    bool IsOnSystemDrive);

/// <summary>
/// Resolves, inspects, and persists the portable Memory folder location.
/// Mirrors memory-location.json in BOTH %LocalAppData%\BRPLAYER and next to BRPLAYER.exe
/// so rebuilding, updating, or moving the App folder never forgets the user's database folder.
/// </summary>
public static class MemoryPathResolver
{
    private sealed record PointerFile(string MemoryFolderPath);

    private static string LocalPointerPath =>
        Path.Combine(AppContext.BaseDirectory, "memory-location.json");

    private static string UserPointerPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BRPLAYER", "memory-location.json");

    public static bool HasConfiguredMemoryDirectory()
    {
        return TryGetConfiguredDirectory() is not null;
    }

    public static string? TryGetConfiguredDirectory()
    {
        var candidates = new List<(string Dir, DateTime PointerTime)>();

        void AddIfValid(string pointerFile)
        {
            string? dir = TryReadPointer(pointerFile);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                candidates.Add((Path.GetFullPath(dir), File.GetLastWriteTimeUtc(pointerFile)));
        }

        AddIfValid(LocalPointerPath);
        AddIfValid(UserPointerPath);

        if (candidates.Count == 0) return null;
        if (candidates.Count == 1) return candidates[0].Dir;

        // If both pointers exist and differ, prefer the one that actually contains playlists,
        // otherwise pick the most recently updated pointer.
        var best = candidates
            .OrderByDescending(c => InspectFolder(c.Dir).DetectedPlaylistCount)
            .ThenByDescending(c => InspectFolder(c.Dir).HasExistingDatabase)
            .ThenByDescending(c => c.PointerTime)
            .First();

        return best.Dir;
    }

    public static string GetSuggestedDefaultDirectory()
    {
        string? existingConfigured = TryGetConfiguredDirectory();
        if (!string.IsNullOrEmpty(existingConfigured))
            return existingConfigured;

        DirectoryInfo? current = new DirectoryInfo(AppContext.BaseDirectory);
        for (int depth = 0; depth < 6 && current is not null; depth++)
        {
            string candidate = Path.Combine(current.FullName, "Memory");
            if (Directory.Exists(candidate) &&
                (File.Exists(Path.Combine(candidate, "memory-manifest.json")) ||
                 File.Exists(Path.Combine(candidate, "brplayer_memory.db")) ||
                 File.Exists(Path.Combine(candidate, "memory-snapshot.json"))))
            {
                return candidate;
            }
            current = current.Parent;
        }

        try
        {
            string sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
            var secondaryDrive = DriveInfo.GetDrives()
                .FirstOrDefault(d => d.IsReady &&
                                     d.DriveType == DriveType.Fixed &&
                                     !string.Equals(d.RootDirectory.FullName, sysRoot, StringComparison.OrdinalIgnoreCase));
            if (secondaryDrive is not null)
                return Path.Combine(secondaryDrive.RootDirectory.FullName, "BRPLAYER_Memory");
        }
        catch { }

        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return string.IsNullOrWhiteSpace(docs)
            ? Path.Combine(AppContext.BaseDirectory, "Memory")
            : Path.Combine(docs, "BRPLAYER_Memory");
    }

    public static MemoryFolderInspection InspectFolder(string folderPath)
    {
        string full = string.IsNullOrWhiteSpace(folderPath)
            ? GetSuggestedDefaultDirectory()
            : Path.GetFullPath(folderPath.Trim());

        string sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        bool isOnSystem = full.StartsWith(sysRoot, StringComparison.OrdinalIgnoreCase);

        bool exists = Directory.Exists(full);
        if (!exists)
            return new MemoryFolderInspection(full, false, false, 0, isOnSystem);

        string dbPath = Path.Combine(full, "brplayer_memory.db");
        string snapPath = Path.Combine(full, "memory-snapshot.json");
        bool hasDb = File.Exists(dbPath) || File.Exists(snapPath);

        int playlistCount = 0;
        if (File.Exists(snapPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(snapPath));
                if (doc.RootElement.TryGetProperty("playlists", out var pls) && pls.ValueKind == JsonValueKind.Array)
                    playlistCount = pls.GetArrayLength();
            }
            catch { }
        }

        return new MemoryFolderInspection(full, true, hasDb, playlistCount, isOnSystem);
    }

    public static string ResolveMemoryDirectory()
    {
        string? configured = TryGetConfiguredDirectory();
        if (!string.IsNullOrWhiteSpace(configured))
        {
            // Keep both pointer files in sync automatically
            MirrorPointerSilent(configured);
            return EnsureStructure(configured);
        }

        string besideExe = Path.Combine(AppContext.BaseDirectory, "Memory");
        if (Directory.Exists(besideExe))
            return EnsureStructure(besideExe);

        DirectoryInfo? current = new DirectoryInfo(AppContext.BaseDirectory);
        for (int depth = 0; depth < 6 && current is not null; depth++)
        {
            string candidate = Path.Combine(current.FullName, "Memory");
            if (File.Exists(Path.Combine(candidate, "memory-manifest.json")) ||
                File.Exists(Path.Combine(candidate, "brplayer_memory.db")) ||
                File.Exists(Path.Combine(candidate, "memory-snapshot.json")))
            {
                return EnsureStructure(candidate);
            }
            current = current.Parent;
        }

        return EnsureStructure(besideExe);
    }

    public static string SaveCustomMemoryDirectory(string folderPath)
    {
        string full = Path.GetFullPath(folderPath.Trim());
        EnsureStructure(full);
        MirrorPointerSilent(full);
        return full;
    }

    public static string EnsureStructure(string folderPath)
    {
        Directory.CreateDirectory(folderPath);
        Directory.CreateDirectory(Path.Combine(folderPath, "Backups"));

        string manifestPath = Path.Combine(folderPath, "memory-manifest.json");
        if (!File.Exists(manifestPath))
        {
            const string manifest = """
            {
              "app": "BRPLAYER",
              "schemaVersion": 1,
              "storageEngine": "SQLite-WAL + AtomicJSON"
            }
            """;
            File.WriteAllText(manifestPath, manifest);
        }
        return folderPath;
    }

    private static void MirrorPointerSilent(string fullFolderPath)
    {
        string json = JsonSerializer.Serialize(new PointerFile(fullFolderPath), new JsonSerializerOptions { WriteIndented = true });

        try
        {
            string? userDir = Path.GetDirectoryName(UserPointerPath);
            if (!string.IsNullOrEmpty(userDir)) Directory.CreateDirectory(userDir);
            File.WriteAllText(UserPointerPath, json);
        }
        catch { }

        try
        {
            File.WriteAllText(LocalPointerPath, json);
        }
        catch { }
    }

    private static string? TryReadPointer(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var ptr = JsonSerializer.Deserialize<PointerFile>(File.ReadAllText(path));
            return ptr?.MemoryFolderPath;
        }
        catch
        {
            return null;
        }
    }
}
