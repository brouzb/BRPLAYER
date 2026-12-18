using System.Text.Encodings.Web;
using System.Text.Json;
using BRPLAYER.Models;

namespace BRPLAYER.Services;

public sealed record SidecarMergeResult(bool Changed, int ImportedSegments, int ImportedNotes)
{
    public static SidecarMergeResult NoChange { get; } = new(false, 0, 0);
}

/// <summary>
/// Persists all Notes (with timestamps), Highlights, and Skips directly inside each course folder
/// as a portable UTF-8 JSON file (BRPLAYER_Annotations.json) using relative file paths.
/// Moving the course folder to any other drive or laptop automatically restores all annotations.
/// </summary>
public sealed class CourseSidecarStore
{
    public const string SidecarFileName = "BRPLAYER_Annotations.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private sealed class CourseSidecarDocument
    {
        public string App { get; set; } = "BRPLAYER";
        public int SchemaVersion { get; set; } = 1;
        public string CourseName { get; set; } = string.Empty;
        public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
        public List<MediaAnnotationEntry> Items { get; set; } = new();
    }

    private sealed class MediaAnnotationEntry
    {
        public string RelativePath { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public List<VideoSegment> Segments { get; set; } = new();
        public List<VideoNote> Notes { get; set; } = new();
    }

    private readonly object _sync = new();
    private Task _pendingWriteTask = Task.CompletedTask;

    public static string? ResolveCourseFolder(CoursePlaylist? playlist)
    {
        if (playlist is null) return null;

        if (!string.IsNullOrWhiteSpace(playlist.SourceFolderPath) && Directory.Exists(playlist.SourceFolderPath))
            return Path.GetFullPath(playlist.SourceFolderPath);

        if (playlist.Items.Count == 0) return null;

        string? commonDir = null;
        foreach (var item in playlist.Items)
        {
            if (string.IsNullOrWhiteSpace(item.FilePath)) continue;
            string? dir = Path.GetDirectoryName(item.FilePath);
            if (string.IsNullOrWhiteSpace(dir)) continue;

            if (commonDir is null)
                commonDir = dir;
            else if (!string.Equals(commonDir, dir, StringComparison.OrdinalIgnoreCase))
                return null;
        }

        return !string.IsNullOrEmpty(commonDir) && Directory.Exists(commonDir)
            ? Path.GetFullPath(commonDir)
            : null;
    }

    public static string? ResolveSidecarPath(CoursePlaylist? playlist)
    {
        string? folder = ResolveCourseFolder(playlist);
        return string.IsNullOrEmpty(folder) ? null : Path.Combine(folder, SidecarFileName);
    }

    public void EnqueueSaveCourseSidecar(CoursePlaylist? playlist)
    {
        if (playlist is null) return;
        string? folder = ResolveCourseFolder(playlist);
        if (string.IsNullOrEmpty(folder)) return;

        string sidecarPath = Path.Combine(folder, SidecarFileName);
        var doc = BuildDocument(playlist, folder);

        // Don't create empty files in untouched course folders; DO update if file already exists
        if (doc.Items.Count == 0 && !File.Exists(sidecarPath))
            return;

        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(doc, JsonOptions);

        lock (_sync)
        {
            _pendingWriteTask = _pendingWriteTask.ContinueWith(
                _ => WriteAtomicBytes(sidecarPath, bytes),
                TaskScheduler.Default);
        }
    }

    public bool SaveCourseSidecarNow(CoursePlaylist? playlist)
    {
        if (playlist is null) return false;
        string? folder = ResolveCourseFolder(playlist);
        if (string.IsNullOrEmpty(folder)) return false;

        string sidecarPath = Path.Combine(folder, SidecarFileName);
        var doc = BuildDocument(playlist, folder);
        if (doc.Items.Count == 0 && !File.Exists(sidecarPath))
            return false;

        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(doc, JsonOptions);
        return WriteAtomicBytes(sidecarPath, bytes);
    }

    public void FlushPendingWrites(int timeoutMs = 1500)
    {
        Task pending;
        lock (_sync) pending = _pendingWriteTask;
        try { pending.Wait(timeoutMs); } catch { }
    }

    public SidecarMergeResult ImportOrMergeSidecar(CoursePlaylist? playlist, bool isFreshImport = false)
    {
        if (playlist is null || playlist.Items.Count == 0)
            return SidecarMergeResult.NoChange;

        string? folder = ResolveCourseFolder(playlist);
        if (string.IsNullOrEmpty(folder))
            return SidecarMergeResult.NoChange;

        string sidecarPath = Path.Combine(folder, SidecarFileName);
        if (!File.Exists(sidecarPath))
            return SidecarMergeResult.NoChange;

        CourseSidecarDocument? doc;
        try
        {
            doc = JsonSerializer.Deserialize<CourseSidecarDocument>(File.ReadAllText(sidecarPath), JsonOptions);
        }
        catch
        {
            return SidecarMergeResult.NoChange;
        }

        if (doc is null || doc.Items.Count == 0)
            return SidecarMergeResult.NoChange;

        var byRelative = new Dictionary<string, MediaAnnotationEntry>(StringComparer.OrdinalIgnoreCase);
        var byFileName = new Dictionary<string, MediaAnnotationEntry>(StringComparer.OrdinalIgnoreCase);
        var duplicateNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in doc.Items)
        {
            string relNorm = NormalizeRelative(entry.RelativePath);
            if (!string.IsNullOrEmpty(relNorm))
                byRelative[relNorm] = entry;

            string fn = string.IsNullOrWhiteSpace(entry.FileName)
                ? Path.GetFileName(relNorm)
                : entry.FileName.Trim();
            if (!string.IsNullOrEmpty(fn))
            {
                if (byFileName.ContainsKey(fn)) duplicateNames.Add(fn);
                else byFileName[fn] = entry;
            }
        }

        bool sidecarIsNewer = isFreshImport || doc.UpdatedUtc > playlist.UpdatedUtc.AddSeconds(2);
        bool changed = false;
        int importedSegs = 0;
        int importedNotes = 0;

        foreach (var item in playlist.Items)
        {
            if (string.IsNullOrWhiteSpace(item.FilePath)) continue;

            string relKey = NormalizeRelative(ComputeRelativePath(folder, item.FilePath));
            MediaAnnotationEntry? match = null;
            if (!string.IsNullOrEmpty(relKey))
                byRelative.TryGetValue(relKey, out match);

            if (match is null)
            {
                string fn = Path.GetFileName(item.FilePath);
                if (!string.IsNullOrEmpty(fn) && !duplicateNames.Contains(fn))
                    byFileName.TryGetValue(fn, out match);
            }

            if (match is null) continue;

            item.Segments ??= new List<VideoSegment>();
            item.Notes ??= new List<VideoNote>();

            // Merge Segments
            if (match.Segments is { Count: > 0 } && (item.Segments.Count == 0 || sidecarIsNewer))
            {
                var existingIds = new HashSet<string>(item.Segments.Select(s => s.Id), StringComparer.Ordinal);
                if (item.Segments.Count == 0 || isFreshImport)
                {
                    item.Segments = match.Segments.Select(s => s.Clone()).ToList();
                    importedSegs += item.Segments.Count;
                    changed = true;
                }
                else
                {
                    foreach (var seg in match.Segments)
                    {
                        if (!existingIds.Contains(seg.Id))
                        {
                            item.Segments.Add(seg.Clone());
                            importedSegs++;
                            changed = true;
                        }
                    }
                }
            }

            // Merge Notes
            if (match.Notes is { Count: > 0 } && (item.Notes.Count == 0 || sidecarIsNewer))
            {
                var existingNoteIds = new HashSet<string>(item.Notes.Select(n => n.Id), StringComparer.Ordinal);
                if (item.Notes.Count == 0 || isFreshImport)
                {
                    item.Notes = match.Notes
                        .Where(n => !string.IsNullOrWhiteSpace(n.Text))
                        .Select(n => n.Clone())
                        .OrderBy(n => n.TimestampSeconds)
                        .ToList();
                    importedNotes += item.Notes.Count;
                    changed = true;
                }
                else
                {
                    foreach (var note in match.Notes)
                    {
                        if (!string.IsNullOrWhiteSpace(note.Text) && !existingNoteIds.Contains(note.Id))
                        {
                            item.Notes.Add(note.Clone());
                            importedNotes++;
                            changed = true;
                        }
                    }
                    item.Notes.Sort((a, b) => a.TimestampSeconds.CompareTo(b.TimestampSeconds));
                }
            }
        }

        if (changed)
            playlist.UpdatedUtc = DateTime.UtcNow;

        return new SidecarMergeResult(changed, importedSegs, importedNotes);
    }

    private static CourseSidecarDocument BuildDocument(CoursePlaylist playlist, string folder)
    {
        var doc = new CourseSidecarDocument
        {
            CourseName = playlist.Name,
            UpdatedUtc = DateTime.UtcNow
        };

        foreach (var item in playlist.Items)
        {
            bool hasSegs = item.Segments is { Count: > 0 };
            bool hasNotes = item.Notes is { Count: > 0 };
            if (!hasSegs && !hasNotes) continue;

            doc.Items.Add(new MediaAnnotationEntry
            {
                RelativePath = NormalizeRelative(ComputeRelativePath(folder, item.FilePath)),
                FileName = Path.GetFileName(item.FilePath),
                Segments = hasSegs ? item.Segments.Select(s => s.Clone()).ToList() : new List<VideoSegment>(),
                Notes = hasNotes
                    ? item.Notes.Where(n => !string.IsNullOrWhiteSpace(n.Text)).Select(n => n.Clone()).OrderBy(n => n.TimestampSeconds).ToList()
                    : new List<VideoNote>()
            });
        }

        return doc;
    }

    private static bool WriteAtomicBytes(string targetPath, byte[] bytes)
    {
        try
        {
            string? dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            string tmp = targetPath + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }
            File.Move(tmp, targetPath, overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string ComputeRelativePath(string rootFolder, string filePath)
    {
        try
        {
            string rel = Path.GetRelativePath(rootFolder, Path.GetFullPath(filePath));
            return rel.StartsWith("..", StringComparison.Ordinal) ? Path.GetFileName(filePath) : rel;
        }
        catch
        {
            return Path.GetFileName(filePath);
        }
    }

    private static string NormalizeRelative(string? path) =>
        string.IsNullOrWhiteSpace(path)
            ? string.Empty
            : path.Replace('\\', '/').Trim().TrimStart('/');
}
