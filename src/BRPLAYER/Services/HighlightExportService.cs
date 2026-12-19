using System.Diagnostics;
using System.Globalization;
using System.Text;
using BRPLAYER.Helpers;
using BRPLAYER.Models;

namespace BRPLAYER.Services;

public enum ExportScope
{
    CurrentFile = 0,
    WholeCourse = 1,
    PerLessonSeparate = 2
}

public enum ExportFormat
{
    VideoMp4_720p = 0,
    VideoMp4_1080p = 1,
    AudioMp3 = 2
}

public sealed record HighlightClipSpec(
    string SourceFilePath,
    string SourceTitle,
    double StartSeconds,
    double EndSeconds,
    bool IsAudioSource)
{
    public double DurationSeconds => Math.Max(0.0, EndSeconds - StartSeconds);
}

public sealed record ExportPreflightSummary(
    IReadOnlyList<HighlightClipSpec> Clips,
    int FileCount,
    double TotalSeconds,
    double EstimatedSizeMB,
    double FreeDiskMB,
    bool IsAllowed,
    string? BlockingReason,
    string? WarningMessage,
    string? FfmpegPath);

public sealed record ExportProgressUpdate(
    int CurrentClipIndex,
    int TotalClips,
    double Percent,
    string StageText);

public sealed record ExportResult(
    bool Success,
    bool WasCancelled,
    string OutputPath,
    string Message);

/// <summary>
/// Offline, laptop-friendly FFmpeg export engine for Highlights:
/// - Normalizes each clip independently (vertical/horizontal/mixed formats -> uniform H.264/AAC MP4 or MP3)
///   with BelowNormal process priority so RAM stays flat and the laptop stays responsive.
/// - Concatenates normalized clips with `-c copy` (instant, zero quality loss).
/// - Enforces realistic duration/disk guardrails so accidental multi-hundred-hour exports cannot freeze the PC.
/// </summary>
public sealed partial class HighlightExportService
{
    public const double MaxVideoExportSeconds = 180.0 * 60.0; // 3 hours hard cap for MP4 video
    public const double MaxAudioExportSeconds = 600.0 * 60.0; // 10 hours hard cap for MP3 audio
    public const double WarnDurationSeconds = 60.0 * 60.0;    // Warn above 60 minutes
    public const int WarnClipCount = 80;

    public static string? ResolveFfmpegPath()
    {
        string baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "Native", "ffmpeg.exe"),
            Path.Combine(baseDir, "ffmpeg.exe"),
            Path.Combine(baseDir, "Tools", "ffmpeg.exe")
        };

        foreach (string c in candidates)
        {
            if (File.Exists(c)) return c;
        }

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    string candidate = Path.Combine(dir, "ffmpeg.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
        }

        return null;
    }

    public static List<HighlightClipSpec> CollectClips(
        CoursePlaylist? playlist,
        MediaItem? currentItem,
        ExportScope scope,
        bool requireFileExistsOnDisk = true)
    {
        var clips = new List<HighlightClipSpec>();
        IEnumerable<MediaItem> sourceItems = scope == ExportScope.CurrentFile
            ? (currentItem is not null ? new[] { currentItem } : Array.Empty<MediaItem>())
            : (playlist?.Items ?? Enumerable.Empty<MediaItem>());

        foreach (var item in sourceItems)
        {
            if (requireFileExistsOnDisk && !item.ExistsOnDisk) continue;
            if (item.Segments is null || item.Segments.Count == 0) continue;

            var ordered = item.Segments
                .Where(s => s.Kind == VideoSegmentKind.Highlight && s.DurationSeconds >= SegmentTimelineService.MinSegmentLength)
                .OrderBy(s => s.StartSeconds);

            foreach (var seg in ordered)
            {
                clips.Add(new HighlightClipSpec(
                    item.FilePath,
                    item.Title,
                    seg.StartSeconds,
                    seg.EndSeconds,
                    item.IsAudio));
            }
        }

        return clips;
    }

    public static ExportPreflightSummary AnalyzePreflight(
        IReadOnlyList<HighlightClipSpec> clips,
        ExportFormat format,
        string? targetDirectory,
        string? ffmpegOverride = null)
    {
        string? ffmpegPath = ffmpegOverride ?? ResolveFfmpegPath();
        int fileCount = clips.Select(c => c.SourceFilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        double totalSec = clips.Sum(c => c.DurationSeconds);

        // Realistic size estimation (MB per minute): 720p ~15 MB/min, 1080p ~28 MB/min, MP3 192k ~1.45 MB/min
        double mbPerMin = format switch
        {
            ExportFormat.VideoMp4_1080p => 28.0,
            ExportFormat.VideoMp4_720p => 15.0,
            _ => 1.45
        };
        double estimatedMB = Math.Max(0.5, (totalSec / 60.0) * mbPerMin);
        double freeDiskMB = GetFreeDiskSpaceMB(targetDirectory);

        if (clips.Count == 0)
        {
            return new ExportPreflightSummary(clips, 0, 0, 0, freeDiskMB, false,
                "No highlighted sections found for the selected scope.", null, ffmpegPath);
        }

        if (string.IsNullOrWhiteSpace(ffmpegPath))
        {
            return new ExportPreflightSummary(clips, fileCount, totalSec, estimatedMB, freeDiskMB, false,
                "ffmpeg.exe was not found in App\\Native or Windows PATH.", null, null);
        }

        bool isVideo = format != ExportFormat.AudioMp3;
        double limitSec = isVideo ? MaxVideoExportSeconds : MaxAudioExportSeconds;
        if (totalSec > limitSec)
        {
            string suggestion = isVideo
                ? "Switch to Audio (MP3) for long compilations, or export Current File only."
                : "Export Current File only or trim some highlights.";
            return new ExportPreflightSummary(clips, fileCount, totalSec, estimatedMB, freeDiskMB, false,
                $"Total highlight duration ({TimeFormatter.FormatCourseDuration(totalSec)}) exceeds the safe laptop limit ({TimeFormatter.FormatCourseDuration(limitSec)}). {suggestion}",
                null, ffmpegPath);
        }

        // Need ~2.2x estimated size (temp normalized clips + final merged file)
        if (freeDiskMB > 0 && freeDiskMB < estimatedMB * 2.2 + 100.0)
        {
            return new ExportPreflightSummary(clips, fileCount, totalSec, estimatedMB, freeDiskMB, false,
                $"Not enough free disk space. Need ~{Math.Ceiling(estimatedMB * 2.2):0} MB, available: {Math.Floor(freeDiskMB):0} MB.",
                null, ffmpegPath);
        }

        string? warning = null;
        if (totalSec > WarnDurationSeconds || clips.Count > WarnClipCount)
        {
            warning = $"Large export ({clips.Count} clips · {TimeFormatter.FormatCourseDuration(totalSec)} · ~{estimatedMB:0} MB). Encoding runs at low CPU priority so you can keep using your laptop.";
        }
        else if (isVideo && clips.All(c => c.IsAudioSource))
        {
            warning = "All highlighted items are audio files — Audio (MP3) is recommended and much faster.";
        }

        return new ExportPreflightSummary(clips, fileCount, totalSec, estimatedMB, freeDiskMB, true, null, warning, ffmpegPath);
    }

    public async Task<ExportResult> ExportAsync(
        IReadOnlyList<HighlightClipSpec> clips,
        ExportFormat format,
        string outputPath,
        IProgress<ExportProgressUpdate>? progress,
        CancellationToken ct)
    {
        string? ffmpegPath = ResolveFfmpegPath();
        if (string.IsNullOrWhiteSpace(ffmpegPath))
            return new ExportResult(false, false, outputPath, "ffmpeg.exe not found.");

        if (clips.Count == 0)
            return new ExportResult(false, false, outputPath, "No highlight clips to export.");

        string workDir = Path.Combine(Path.GetTempPath(), "BRPLAYER_Export_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(workDir);

        try
        {
            string ext = format == ExportFormat.AudioMp3 ? ".mp3" : ".mp4";
            var normalizedParts = new List<string>(clips.Count);

            for (int i = 0; i < clips.Count; i++)
            {
                ct.ThrowIfCancellationRequested();

                var clip = clips[i];
                double pct = (i / (double)(clips.Count + 1)) * 100.0;
                progress?.Report(new ExportProgressUpdate(
                    i + 1, clips.Count, pct,
                    $"Encoding clip {i + 1} / {clips.Count} · {clip.SourceTitle} ({TimeFormatter.FormatDuration(clip.StartSeconds)}–{TimeFormatter.FormatDuration(clip.EndSeconds)})"));

                string partPath = Path.Combine(workDir, $"part_{i:0000}{ext}");
                string args = BuildClipNormalizeArgs(clip, format, partPath);

                var (ok, err) = await RunFfmpegAsync(ffmpegPath, args, ct);
                if (!ok)
                {
                    return new ExportResult(false, false, outputPath,
                        $"Failed on clip {i + 1} ({clip.SourceTitle}): {err}");
                }

                normalizedParts.Add(partPath);
            }

            ct.ThrowIfCancellationRequested();
            progress?.Report(new ExportProgressUpdate(
                clips.Count, clips.Count, 95.0,
                "Merging all normalized highlight clips into final file..."));

            string? outDir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);

            if (normalizedParts.Count == 1)
            {
                File.Copy(normalizedParts[0], outputPath, overwrite: true);
            }
            else
            {
                string concatFile = Path.Combine(workDir, "concat_list.txt");
                var sb = new StringBuilder();
                foreach (string p in normalizedParts)
                {
                    string escaped = p.Replace("'", "'\\''");
                    sb.AppendLine($"file '{escaped}'");
                }
                await File.WriteAllTextAsync(concatFile, sb.ToString(), new UTF8Encoding(false), ct);

                string mergeArgs = format == ExportFormat.AudioMp3
                    ? $"-y -f concat -safe 0 -i \"{concatFile}\" -c copy \"{outputPath}\""
                    : $"-y -f concat -safe 0 -i \"{concatFile}\" -c copy -movflags +faststart \"{outputPath}\"";

                var (mergeOk, mergeErr) = await RunFfmpegAsync(ffmpegPath, mergeArgs, ct);
                if (!mergeOk)
                    return new ExportResult(false, false, outputPath, $"Final merge failed: {mergeErr}");
            }

            progress?.Report(new ExportProgressUpdate(clips.Count, clips.Count, 100.0, "Export complete!"));
            return new ExportResult(true, false, outputPath, $"Exported {clips.Count} highlight clip(s) successfully.");
        }
        catch (OperationCanceledException)
        {
            try { if (File.Exists(outputPath)) File.Delete(outputPath); } catch { }
            return new ExportResult(false, true, outputPath, "Export cancelled.");
        }
        catch (Exception ex)
        {
            return new ExportResult(false, false, outputPath, $"Export error: {ex.Message}");
        }
        finally
        {
            try { if (Directory.Exists(workDir)) Directory.Delete(workDir, recursive: true); } catch { }
        }
    }

    internal static string BuildClipNormalizeArgs(HighlightClipSpec clip, ExportFormat format, string partOutputPath)
    {
        string ss = clip.StartSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        string dur = Math.Max(0.25, clip.DurationSeconds).ToString("0.###", CultureInfo.InvariantCulture);

        if (format == ExportFormat.AudioMp3)
        {
            return $"-y -ss {ss} -i \"{clip.SourceFilePath}\" -t {dur} -vn -ac 2 -ar 44100 -c:a libmp3lame -b:a 192k \"{partOutputPath}\"";
        }

        int w = format == ExportFormat.VideoMp4_1080p ? 1920 : 1280;
        int h = format == ExportFormat.VideoMp4_1080p ? 1080 : 720;

        // If an audio-only file is inside a mixed video course, generate a clean dark 16:9 canvas for it
        if (clip.IsAudioSource)
        {
            return $"-y -f lavfi -i color=c=#141416:s={w}x{h}:r=30 -ss {ss} -i \"{clip.SourceFilePath}\" -t {dur} " +
                   $"-shortest -c:v libx264 -preset veryfast -crf 24 -pix_fmt yuv420p -c:a aac -b:a 160k -ac 2 -ar 48000 \"{partOutputPath}\"";
        }

        // Uniform scale + black letterbox/pillarbox so vertical (9:16) & horizontal (16:9) & mixed resolutions merge flawlessly
        string vf = $"scale={w}:{h}:force_original_aspect_ratio=decrease,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2:color=#141416,fps=30,format=yuv420p,setsar=1";
        return $"-y -ss {ss} -i \"{clip.SourceFilePath}\" -t {dur} -vf \"{vf}\" " +
               $"-c:v libx264 -preset veryfast -crf 23 -c:a aac -b:a 160k -ac 2 -ar 48000 -movflags +faststart \"{partOutputPath}\"";
    }

    private static async Task<(bool Ok, string Error)> RunFfmpegAsync(string ffmpegPath, string args, CancellationToken ct)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            }
        };

        var errLines = new Queue<string>(8);
        proc.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            lock (errLines)
            {
                if (errLines.Count >= 8) errLines.Dequeue();
                errLines.Enqueue(e.Data);
            }
        };

        proc.Start();
        try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        proc.BeginErrorReadLine();
        proc.BeginOutputReadLine();

        using var reg = ct.Register(() =>
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        });

        await proc.WaitForExitAsync(ct);
        if (proc.ExitCode == 0)
            return (true, string.Empty);

        string tail;
        lock (errLines) tail = string.Join(" | ", errLines.TakeLast(3));
        return (false, string.IsNullOrWhiteSpace(tail) ? $"Exit code {proc.ExitCode}" : tail);
    }

    private static double GetFreeDiskSpaceMB(string? folderPath)
    {
        try
        {
            string probe = string.IsNullOrWhiteSpace(folderPath) ? Path.GetTempPath() : folderPath;
            string? root = Path.GetPathRoot(Path.GetFullPath(probe));
            if (string.IsNullOrEmpty(root)) return 0;
            var di = new DriveInfo(root);
            return di.IsReady ? di.AvailableFreeSpace / (1024.0 * 1024.0) : 0;
        }
        catch
        {
            return 0;
        }
    }
}

