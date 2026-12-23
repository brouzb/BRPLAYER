using System.Diagnostics;
using System.Globalization;
using System.Text;
using BRPLAYER.Models;

namespace BRPLAYER.Services;

/// <summary>
/// Offline background media duration scanner powered by bundled ffprobe.exe.
/// Enables accurate Total Course Duration & Percentage sliders before playing every episode.
/// </summary>
public sealed class MediaProbeService
{
    private readonly string _ffprobePath;

    public MediaProbeService()
    {
        _ffprobePath = ResolveFfprobePath();
    }

    private static string ResolveFfprobePath()
    {
        string baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "Native", "ffprobe.exe"),
            Path.Combine(baseDir, "Native", "FFmpeg", "ffprobe.exe"),
            Path.Combine(baseDir, "FFmpeg", "ffprobe.exe"),
            Path.Combine(baseDir, "ffprobe.exe"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "Native", "ffprobe.exe")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "Native", "FFmpeg", "ffprobe.exe"))
        };
        foreach (string c in candidates)
        {
            if (File.Exists(c)) return c;
        }
        return "ffprobe";
    }

    public async Task<double> ProbeDurationSecondsAsync(string filePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return 0.0;

        try
        {
            using var proc = new Process();
            proc.StartInfo = new ProcessStartInfo
            {
                FileName = _ffprobePath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            proc.StartInfo.ArgumentList.Add("-v");
            proc.StartInfo.ArgumentList.Add("error");
            proc.StartInfo.ArgumentList.Add("-show_entries");
            proc.StartInfo.ArgumentList.Add("format=duration");
            proc.StartInfo.ArgumentList.Add("-of");
            proc.StartInfo.ArgumentList.Add("default=noprint_wrappers=1:nokey=1");
            proc.StartInfo.ArgumentList.Add(filePath);

            if (!proc.Start()) return 0.0;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(6));

            string output = await proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            await proc.WaitForExitAsync(timeoutCts.Token);

            if (proc.ExitCode == 0 &&
                double.TryParse(output.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) &&
                seconds > 0 && !double.IsNaN(seconds) && !double.IsInfinity(seconds))
            {
                return seconds;
            }
        }
        catch
        {
            // Fallback: duration will also be populated by libmpv upon playback
        }
        return 0.0;
    }

    public async Task<int> ProbePlaylistDurationsAsync(
        CoursePlaylist playlist,
        Action<MediaItem>? onItemProbed = null,
        CancellationToken ct = default)
    {
        var targets = playlist.Items.Where(i => i.DurationSeconds <= 0.01 && i.ExistsOnDisk).ToList();
        if (targets.Count == 0) return 0;

        int updated = 0;
        using var gate = new SemaphoreSlim(4);
        var tasks = targets.Select(async item =>
        {
            await gate.WaitAsync(ct);
            try
            {
                double sec = await ProbeDurationSecondsAsync(item.FilePath, ct);
                if (sec > 0.01)
                {
                    item.DurationSeconds = sec;
                    Interlocked.Increment(ref updated);
                    onItemProbed?.Invoke(item);
                }
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(tasks);
        return updated;
    }
}
