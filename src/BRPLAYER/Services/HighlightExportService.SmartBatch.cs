using BRPLAYER.Helpers;
using BRPLAYER.Models;

namespace BRPLAYER.Services;

public sealed record SmartExportRecommendation(
    ExportScope RecommendedScope,
    bool IsHeavyWholeCourse,
    string? RecommendationBanner,
    string? HeavyCombinedWarning);

public sealed partial class HighlightExportService
{
    // Realistic laptop thresholds for deciding when a single merged course file becomes heavy/impractical
    public const double SmartHeavyVideoSeconds = 45.0 * 60.0;   // > 45 min combined video
    public const int SmartHeavyVideoClipCount = 35;             // > 35 clips combined
    public const double SmartHeavyVideoSizeMB = 550.0;          // > ~550 MB estimated MP4
    public const int SmartHeavyManyLessonsCount = 10;           // >= 10 lessons AND > 25 min
    public const double SmartHeavyManyLessonsSeconds = 25.0 * 60.0;

    public const double SmartHeavyAudioSeconds = 180.0 * 60.0;  // > 3 hours combined MP3
    public const int SmartHeavyAudioClipCount = 70;
    public const double SmartHeavyAudioSizeMB = 260.0;

    public static SmartExportRecommendation EvaluateWholeCourseHeaviness(
        IReadOnlyList<HighlightClipSpec> courseClips,
        ExportFormat format)
    {
        if (courseClips is null || courseClips.Count == 0)
            return new SmartExportRecommendation(ExportScope.WholeCourse, false, null, null);

        int lessonCount = courseClips.Select(c => c.SourceFilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        double totalSec = courseClips.Sum(c => c.DurationSeconds);
        double mbPerMin = format switch
        {
            ExportFormat.VideoMp4_1080p => 28.0,
            ExportFormat.VideoMp4_720p => 15.0,
            _ => 1.45
        };
        double estMB = Math.Max(0.5, (totalSec / 60.0) * mbPerMin);
        bool isVideo = format != ExportFormat.AudioMp3;

        bool isHeavy = isVideo
            ? (totalSec > SmartHeavyVideoSeconds ||
               courseClips.Count > SmartHeavyVideoClipCount ||
               estMB > SmartHeavyVideoSizeMB ||
               (lessonCount >= SmartHeavyManyLessonsCount && totalSec > SmartHeavyManyLessonsSeconds))
            : (totalSec > SmartHeavyAudioSeconds ||
               courseClips.Count > SmartHeavyAudioClipCount ||
               estMB > SmartHeavyAudioSizeMB);

        if (!isHeavy)
            return new SmartExportRecommendation(ExportScope.WholeCourse, false, null, null);

        string stats = $"{courseClips.Count} clips · {TimeFormatter.FormatCourseDuration(totalSec)} · ~{estMB:0} MB across {lessonCount} lesson(s)";

        if (lessonCount > 1)
        {
            return new SmartExportRecommendation(
                RecommendedScope: ExportScope.PerLessonSeparate,
                IsHeavyWholeCourse: true,
                RecommendationBanner: $"Smart default: Whole-course highlights are large ({stats}). Selected 'Separate File per Lesson' for faster, safer export — you can still switch to Whole Course above if you prefer one merged file.",
                HeavyCombinedWarning: $"Heavy single-file export ({stats}). Combining everything into one file will take longer and produce a large output. Consider 'Separate File per Lesson' or Audio (MP3).");
        }

        return new SmartExportRecommendation(
            RecommendedScope: ExportScope.WholeCourse,
            IsHeavyWholeCourse: true,
            RecommendationBanner: null,
            HeavyCombinedWarning: $"Large highlight export ({stats}). Encoding runs at low CPU priority; switch to Audio (MP3) if you want a much faster, lighter file.");
    }

    public static ExportPreflightSummary AnalyzePreflightForScope(
        IReadOnlyList<HighlightClipSpec> clips,
        ExportFormat format,
        ExportScope scope,
        string? targetDirectory,
        string? ffmpegOverride = null)
    {
        if (scope != ExportScope.PerLessonSeparate)
        {
            var basePre = AnalyzePreflight(clips, format, targetDirectory, ffmpegOverride);
            if (scope == ExportScope.WholeCourse && basePre.IsAllowed && string.IsNullOrWhiteSpace(basePre.WarningMessage))
            {
                var rec = EvaluateWholeCourseHeaviness(clips, format);
                if (rec.IsHeavyWholeCourse && !string.IsNullOrWhiteSpace(rec.HeavyCombinedWarning))
                    return basePre with { WarningMessage = rec.HeavyCombinedWarning };
            }
            return basePre;
        }

        string? ffmpegPath = ffmpegOverride ?? ResolveFfmpegPath();
        var groups = GroupClipsByLesson(clips);
        int fileCount = groups.Count;
        double totalSec = clips.Sum(c => c.DurationSeconds);

        double mbPerMin = format switch
        {
            ExportFormat.VideoMp4_1080p => 28.0,
            ExportFormat.VideoMp4_720p => 15.0,
            _ => 1.45
        };
        double estimatedTotalMB = Math.Max(0.5, (totalSec / 60.0) * mbPerMin);
        double maxLessonSec = groups.Count > 0 ? groups.Max(g => g.Clips.Sum(c => c.DurationSeconds)) : 0.0;
        double maxLessonMB = Math.Max(0.5, (maxLessonSec / 60.0) * mbPerMin);
        double freeDiskMB = GetFreeDiskSpaceMB(targetDirectory);

        if (clips.Count == 0)
        {
            return new ExportPreflightSummary(clips, 0, 0, 0, freeDiskMB, false,
                "No highlighted sections found in this course.", null, ffmpegPath);
        }

        if (string.IsNullOrWhiteSpace(ffmpegPath))
        {
            return new ExportPreflightSummary(clips, fileCount, totalSec, estimatedTotalMB, freeDiskMB, false,
                "ffmpeg.exe was not found in App\\Native or Windows PATH.", null, null);
        }

        bool isVideo = format != ExportFormat.AudioMp3;
        double perLessonLimit = isVideo ? MaxVideoExportSeconds : MaxAudioExportSeconds;
        if (maxLessonSec > perLessonLimit)
        {
            return new ExportPreflightSummary(clips, fileCount, totalSec, estimatedTotalMB, freeDiskMB, false,
                $"One lesson's highlights ({TimeFormatter.FormatCourseDuration(maxLessonSec)}) exceed the single-file safety limit ({TimeFormatter.FormatCourseDuration(perLessonLimit)}). Switch to Audio (MP3) or trim highlights.",
                null, ffmpegPath);
        }

        // Per-lesson export only holds temp files for ONE lesson at a time!
        double requiredDiskMB = estimatedTotalMB + (maxLessonMB * 1.25) + 100.0;
        if (freeDiskMB > 0 && freeDiskMB < requiredDiskMB)
        {
            return new ExportPreflightSummary(clips, fileCount, totalSec, estimatedTotalMB, freeDiskMB, false,
                $"Not enough free disk space. Need ~{Math.Ceiling(requiredDiskMB):0} MB, available: {Math.Floor(freeDiskMB):0} MB.",
                null, ffmpegPath);
        }

        string? warning = null;
        if (isVideo && clips.All(c => c.IsAudioSource))
        {
            warning = "All highlighted items are audio files — Audio (MP3) is recommended and much faster.";
        }
        else if (totalSec > 120.0 * 60.0)
        {
            warning = $"Batch exporting {fileCount} separate files ({TimeFormatter.FormatCourseDuration(totalSec)} total · ~{estimatedTotalMB:0} MB). Runs at low CPU priority so your laptop stays responsive.";
        }

        return new ExportPreflightSummary(clips, fileCount, totalSec, estimatedTotalMB, freeDiskMB, true, null, warning, ffmpegPath);
    }

    public async Task<ExportResult> ExportPerLessonAsync(
        IReadOnlyList<HighlightClipSpec> clips,
        ExportFormat format,
        string outputFolder,
        IProgress<ExportProgressUpdate>? progress,
        CancellationToken ct)
    {
        var groups = GroupClipsByLesson(clips);
        if (groups.Count == 0)
            return new ExportResult(false, false, outputFolder, "No highlight clips to export.");

        Directory.CreateDirectory(outputFolder);
        string ext = format == ExportFormat.AudioMp3 ? ".mp3" : ".mp4";
        int totalLessons = groups.Count;
        int totalClips = clips.Count;
        int completedClips = 0;
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < totalLessons; i++)
        {
            ct.ThrowIfCancellationRequested();
            var grp = groups[i];
            string cleanTitle = SanitizeBatchFileName(grp.Title);
            string baseFile = $"{i + 1:D2}_{cleanTitle}_Highlights";
            string fileName = baseFile + ext;
            int suffix = 2;
            while (!usedNames.Add(fileName))
                fileName = $"{baseFile}_{suffix++}{ext}";

            string targetFile = Path.Combine(outputFolder, fileName);
            int lessonIndex = i;
            int clipsBeforeThis = completedClips;

            var subProgress = new Progress<ExportProgressUpdate>(u =>
            {
                double globalPct = ((clipsBeforeThis + (u.Percent / 100.0) * grp.Clips.Count) / Math.Max(1, totalClips)) * 100.0;
                progress?.Report(new ExportProgressUpdate(
                    clipsBeforeThis + u.CurrentClipIndex,
                    totalClips,
                    Math.Clamp(globalPct, 0.0, 99.5),
                    $"[Lesson {lessonIndex + 1}/{totalLessons}] {grp.Title} — {u.StageText}"));
            });

            var res = await ExportAsync(grp.Clips, format, targetFile, subProgress, ct);
            if (!res.Success)
            {
                if (res.WasCancelled)
                    return new ExportResult(false, true, outputFolder, $"Cancelled after exporting {i} of {totalLessons} lesson(s).");
                return new ExportResult(false, false, outputFolder, $"Failed on lesson {i + 1} ({grp.Title}): {res.Message}");
            }

            completedClips += grp.Clips.Count;
        }

        progress?.Report(new ExportProgressUpdate(totalClips, totalClips, 100.0, $"Done! Exported {totalLessons} separate lesson files."));
        return new ExportResult(true, false, outputFolder, $"Exported {totalLessons} separate highlight files to {outputFolder}");
    }

    private sealed record LessonClipGroup(string SourceFilePath, string Title, List<HighlightClipSpec> Clips);

    private static List<LessonClipGroup> GroupClipsByLesson(IReadOnlyList<HighlightClipSpec> clips)
    {
        var result = new List<LessonClipGroup>();
        var map = new Dictionary<string, LessonClipGroup>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in clips)
        {
            if (!map.TryGetValue(c.SourceFilePath, out var grp))
            {
                grp = new LessonClipGroup(c.SourceFilePath, c.SourceTitle, new List<HighlightClipSpec>());
                map[c.SourceFilePath] = grp;
                result.Add(grp);
            }
            grp.Clips.Add(c);
        }
        return result;
    }

    private static string SanitizeBatchFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Lesson";
        var invalid = Path.GetInvalidFileNameChars();
        string cleaned = new string(name.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim();
        if (cleaned.Length > 70) cleaned = cleaned[..70].TrimEnd();
        return string.IsNullOrWhiteSpace(cleaned) ? "Lesson" : cleaned;
    }
}
