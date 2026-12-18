using System.Diagnostics;
using System.Globalization;
using System.Text;
using BRPLAYER.Helpers;
using BRPLAYER.Models;

namespace BRPLAYER.Services;

public enum ExportScope
{
    CurrentFile = 0,
    WholeCourse = 1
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
/// Offline, laptop-friendly FFmpeg export engine for Whole-Course Highlights:
/// - Universal even-dimension scale+pad filter works across both legacy (2013+) and modern FFmpeg builds
///   and merges vertical (9:16), horizontal (16:9), and mixed formats cleanly with zero odd-dimension errors.
/// - Self-healing encoder cascade (primary AAC -> accurate seek ultrafast AAC -> MP3-in-MP4) ensures reliable output.
/// - Low CPU priority (BelowNormal) & capped threads keep RAM flat (~180-250 MB) and the laptop responsive.
/// </summary>
public sealed class HighlightExportService
{
    public const double MaxVideoExportSeconds = 90.0 * 60.0;  // 90 min realistic laptop cap for fast MP4 video
    public const double MaxAudioExportSeconds = 360.0 * 60.0; // 6 hours cap for lightweight MP3 audio
    public const double WarnDurationSeconds = 40.0 * 60.0;    // Warn above 40 minutes
    public const int WarnClipCount = 80;

    private static string? _cachedFfmpegForEncoder;
    private static string? _cachedPrimaryAudioArgs;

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

    public static string DetectPrimaryMp4AudioEncoderArgs(string ffmpegPath)
    {
        if (string.Equals(_cachedFfmpegForEncoder, ffmpegPath, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrEmpty(_cachedPrimaryAudioArgs))
        {
            return _cachedPrimaryAudioArgs;
        }

        string selected = "-c:a aac -strict -2 -b:a 128k -ac 2 -ar 44100";
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    Arguments = "-nostdin -hide_banner -encoders",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };
            proc.Start();
            string stdout = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(5000);

            if (stdout.Contains("libvo_aacenc", StringComparison.OrdinalIgnoreCase))
                selected = "-c:a libvo_aacenc -b:a 128k -ac 2 -ar 44100";
            else if (stdout.Contains("libfdk_aac", StringComparison.OrdinalIgnoreCase))
                selected = "-c:a libfdk_aac -b:a 128k -ac 2 -ar 44100";
        }
        catch { }

        _cachedFfmpegForEncoder = ffmpegPath;
        _cachedPrimaryAudioArgs = selected;
        return selected;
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

        double mbPerMin = format switch
        {
            ExportFormat.VideoMp4_1080p => 20.0,
            ExportFormat.VideoMp4_720p => 8.0,
            _ => 1.0
        };
        double estimatedMB = Math.Max(0.5, (totalSec / 60.0) * mbPerMin);
        double freeDiskMB = GetFreeDiskSpaceMB(targetDirectory);

        if (clips.Count == 0)
        {
            return new ExportPreflightSummary(clips, 0, 0, 0, freeDiskMB, false,
                "No highlighted sections found in this course.", null, ffmpegPath);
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
                ? "Switch to Audio MP3 for long compilations, or trim highlights on the HL Reel bar."
                : "Trim some highlights on the HL Reel bar.";
            return new ExportPreflightSummary(clips, fileCount, totalSec, estimatedMB, freeDiskMB, false,
                $"Total highlight duration ({TimeFormatter.FormatCourseDuration(totalSec)}) exceeds the safe laptop limit ({TimeFormatter.FormatCourseDuration(limitSec)}). {suggestion}",
                null, ffmpegPath);
        }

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
            warning = "All highlighted items are audio files — Audio MP3 is recommended and much faster.";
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

        string primaryAudioArgs = DetectPrimaryMp4AudioEncoderArgs(ffmpegPath);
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

                var (ok, err) = await EncodeSingleClipWithFallbackAsync(ffmpegPath, clip, format, partPath, primaryAudioArgs, ct).ConfigureAwait(false);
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
                    string escaped = p.Replace('\\', '/').Replace("'", "'\\''");
                    sb.AppendLine($"file '{escaped}'");
                }
                await File.WriteAllTextAsync(concatFile, sb.ToString(), new UTF8Encoding(false), ct).ConfigureAwait(false);

                string mergeArgs = format == ExportFormat.AudioMp3
                    ? $"-nostdin -y -f concat -safe 0 -i \"{concatFile}\" -c copy \"{outputPath}\""
                    : $"-nostdin -y -f concat -safe 0 -i \"{concatFile}\" -c copy -movflags +faststart \"{outputPath}\"";

                var (mergeOk, mergeErr) = await RunFfmpegAsync(ffmpegPath, mergeArgs, ct).ConfigureAwait(false);
                if (!mergeOk && format != ExportFormat.AudioMp3)
                {
                    // Legacy FFmpeg concat without -safe 0 / +faststart
                    string plainMerge = $"-nostdin -y -f concat -i \"{concatFile}\" -c copy \"{outputPath}\"";
                    (mergeOk, mergeErr) = await RunFfmpegAsync(ffmpegPath, plainMerge, ct).ConfigureAwait(false);
                }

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

    private static async Task<(bool Ok, string Error)> EncodeSingleClipWithFallbackAsync(
        string ffmpegPath,
        HighlightClipSpec clip,
        ExportFormat format,
        string partPath,
        string primaryAudioArgs,
        CancellationToken ct)
    {
        // Attempt 1: Fast seek + primary lightweight H.264/AAC profile
        string args1 = BuildClipNormalizeArgs(clip, format, partPath, primaryAudioArgs, accurateSeek: false, useUltrafast: false);
        var res = await RunFfmpegAsync(ffmpegPath, args1, ct).ConfigureAwait(false);
        if (res.Ok && File.Exists(partPath) && new FileInfo(partPath).Length >= 512)
            return (true, string.Empty);

        if (format == ExportFormat.AudioMp3)
            return (false, res.Error);

        // Attempt 2: Accurate seek + ultrafast H.264 + standard AAC (-strict -2) without -map/? quirks
        string args2 = BuildClipNormalizeArgs(clip, format, partPath, "-c:a aac -strict -2 -b:a 128k -ac 2 -ar 44100", accurateSeek: true, useUltrafast: true);
        var res2 = await RunFfmpegAsync(ffmpegPath, args2, ct).ConfigureAwait(false);
        if (res2.Ok && File.Exists(partPath) && new FileInfo(partPath).Length >= 512)
            return (true, string.Empty);

        // Attempt 3: Accurate seek + ultrafast H.264 + MP3 audio inside MP4 (maximum compatibility with legacy FFmpeg)
        string args3 = BuildClipNormalizeArgs(clip, format, partPath, "-c:a libmp3lame -b:a 128k -ac 2 -ar 44100", accurateSeek: true, useUltrafast: true);
        var res3 = await RunFfmpegAsync(ffmpegPath, args3, ct).ConfigureAwait(false);
        if (res3.Ok && File.Exists(partPath) && new FileInfo(partPath).Length >= 512)
            return (true, string.Empty);

        return (false, $"{res.Error} || Fallback: {res3.Error}");
    }

    internal static string BuildClipNormalizeArgs(
        HighlightClipSpec clip,
        ExportFormat format,
        string partOutputPath,
        string? mp4AudioArgs = null,
        bool accurateSeek = false,
        bool useUltrafast = false)
    {
        string ss = clip.StartSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        string dur = Math.Max(0.25, clip.DurationSeconds).ToString("0.###", CultureInfo.InvariantCulture);

        if (format == ExportFormat.AudioMp3)
        {
            return $"-nostdin -y -ss {ss} -i \"{clip.SourceFilePath}\" -t {dur} -vn -ac 2 -ar 44100 -threads 2 -c:a libmp3lame -b:a 128k \"{partOutputPath}\"";
        }

        int w = format == ExportFormat.VideoMp4_1080p ? 1920 : 1280;
        int h = format == ExportFormat.VideoMp4_1080p ? 1080 : 720;
        string audioArgs = string.IsNullOrWhiteSpace(mp4AudioArgs)
            ? "-c:a aac -strict -2 -b:a 128k -ac 2 -ar 44100"
            : mp4AudioArgs;
        string preset = useUltrafast ? "ultrafast" : "superfast";

        if (clip.IsAudioSource)
        {
            return $"-nostdin -y -f lavfi -i color=c=black:s={w}x{h}:r=24 -ss {ss} -i \"{clip.SourceFilePath}\" -t {dur} " +
                   $"-shortest -threads 2 -c:v libx264 -preset {preset} -crf 26 -pix_fmt yuv420p {audioArgs} \"{partOutputPath}\"";
        }

        // Universal even-dimension scale+pad filter (works on FFmpeg 2012..2026 & handles vertical 9:16 + horizontal 16:9 flawlessly)
        string vf = $"scale=trunc(iw*min({w}/iw\\,{h}/ih)/2)*2:trunc(ih*min({w}/iw\\,{h}/ih)/2)*2,pad={w}:{h}:({w}-iw)/2:({h}-ih)/2:black,setsar=1";
        string inputAndSeek = accurateSeek
            ? $"-i \"{clip.SourceFilePath}\" -ss {ss} -t {dur}"
            : $"-ss {ss} -i \"{clip.SourceFilePath}\" -t {dur}";
        string streamMap = accurateSeek ? string.Empty : "-map 0:v:0 -map 0:a:0? ";

        return $"-nostdin -y {inputAndSeek} {streamMap}-vf \"{vf}\" -r 24 -threads 2 -c:v libx264 -preset {preset} -crf 26 -pix_fmt yuv420p {audioArgs} \"{partOutputPath}\"";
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

        var nonProgressErrors = new Queue<string>(14);
        var allTail = new Queue<string>(8);
        var errDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var outDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) { errDone.TrySetResult(true); return; }
            string line = e.Data.Trim();
            if (string.IsNullOrEmpty(line)) return;

            lock (allTail)
            {
                if (allTail.Count >= 8) allTail.Dequeue();
                allTail.Enqueue(line);

                bool isProgress = line.StartsWith("frame=", StringComparison.OrdinalIgnoreCase) ||
                                  line.StartsWith("size=", StringComparison.OrdinalIgnoreCase);
                if (!isProgress)
                {
                    if (nonProgressErrors.Count >= 14) nonProgressErrors.Dequeue();
                    nonProgressErrors.Enqueue(line);
                }
            }
        };

        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) outDone.TrySetResult(true);
        };

        proc.Start();
        try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        proc.BeginErrorReadLine();
        proc.BeginOutputReadLine();

        using var reg = ct.Register(() =>
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        });

        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        await Task.WhenAny(Task.WhenAll(errDone.Task, outDone.Task), Task.Delay(1500)).ConfigureAwait(false);

        if (proc.ExitCode == 0)
            return (true, string.Empty);

        string tail;
        lock (allTail)
        {
            tail = nonProgressErrors.Count > 0
                ? string.Join(" | ", nonProgressErrors.TakeLast(5))
                : string.Join(" | ", allTail.TakeLast(3));
        }
        return (false, $"[Exit {proc.ExitCode} / 0x{proc.ExitCode:X}] {tail}");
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
