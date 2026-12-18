using System.Diagnostics;
using BRPLAYER.Services;

namespace BRPLAYER.Helpers;

public static class Phase27Verifier
{
    public static string RunAllChecks()
    {
        string? ffmpeg = HighlightExportService.ResolveFfmpegPath();
        if (string.IsNullOrWhiteSpace(ffmpeg))
            return "FfmpegFound:False";

        string tmpDir = Path.Combine(Path.GetTempPath(), "BRPLAYER_P27_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmpDir);

        try
        {
            string horizVid = Path.Combine(tmpDir, "h_clip.mp4");
            string vertVid = Path.Combine(tmpDir, "v_clip.mp4");

            bool genH = RunQuickFfmpeg(ffmpeg, $"-nostdin -y -f lavfi -i testsrc=duration=2:size=320x180:rate=25 -f lavfi -i sine=frequency=440:duration=2 -c:v libx264 -preset ultrafast -pix_fmt yuv420p -c:a aac -strict -2 \"{horizVid}\"");
            bool genV = RunQuickFfmpeg(ffmpeg, $"-nostdin -y -f lavfi -i testsrc=duration=2:size=180x320:rate=25 -f lavfi -i sine=frequency=660:duration=2 -c:v libx264 -preset ultrafast -pix_fmt yuv420p -c:a aac -strict -2 \"{vertVid}\"");

            if (!genH || !genV)
                return $"SyntheticGen:False (H={genH}, V={genV})";

            var clips = new List<HighlightClipSpec>
            {
                new(horizVid, "Horizontal Lesson", 0.2, 1.4, false),
                new(vertVid, "Vertical Lesson", 0.2, 1.4, false)
            };

            var svc = new HighlightExportService();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));

            string outMp4 = Path.Combine(tmpDir, "merged_highlights.mp4");
            var mp4Res = Task.Run(() => svc.ExportAsync(clips, ExportFormat.VideoMp4_720p, outMp4, null, cts.Token))
                .GetAwaiter().GetResult();
            bool mp4Ok = mp4Res.Success && File.Exists(outMp4) && new FileInfo(outMp4).Length > 5000;

            string outMp3 = Path.Combine(tmpDir, "merged_highlights.mp3");
            var mp3Res = Task.Run(() => svc.ExportAsync(clips, ExportFormat.AudioMp3, outMp3, null, cts.Token))
                .GetAwaiter().GetResult();
            bool mp3Ok = mp3Res.Success && File.Exists(outMp3) && new FileInfo(outMp3).Length > 3000;

            string mp4Info = mp4Ok ? $"True({new FileInfo(outMp4).Length / 1024}KB)" : $"False({mp4Res.Message})";
            string mp3Info = mp3Ok ? $"True({new FileInfo(outMp3).Length / 1024}KB)" : $"False({mp3Res.Message})";

            return $"RealMixedMp4Export:{mp4Info} | RealMp3Export:{mp3Info}";
        }
        finally
        {
            try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true); } catch { }
        }
    }

    private static bool RunQuickFfmpeg(string ffmpegPath, string args)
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
                RedirectStandardOutput = false
            }
        };
        proc.Start();
        proc.StandardError.ReadToEnd();
        bool exited = proc.WaitForExit(15000);
        if (!exited)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            return false;
        }
        return proc.ExitCode == 0;
    }
}
