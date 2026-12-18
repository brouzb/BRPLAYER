using BRPLAYER.Controls;
using BRPLAYER.Models;
using BRPLAYER.Services;

namespace BRPLAYER.Helpers;

public static class Phase25Verifier
{
    public static string RunAllChecks()
    {
        string? ffmpeg = HighlightExportService.ResolveFfmpegPath();
        bool ffmpegFound = !string.IsNullOrWhiteSpace(ffmpeg);

        // 1. Verify hard laptop safety cap blocks 200-hour video export cleanly
        var hugeClip = new HighlightClipSpec("a.mp4", "Huge", 0, 200 * 3600, false);
        var blocked = HighlightExportService.AnalyzePreflight(
            new[] { hugeClip }, ExportFormat.VideoMp4_720p, Path.GetTempPath(), ffmpegOverride: "ffmpeg.exe");
        bool capBlocksHugeOk = !blocked.IsAllowed && !string.IsNullOrWhiteSpace(blocked.BlockingReason);

        // 2. Verify warning triggers above 60 minutes while remaining allowed
        var longClip = new HighlightClipSpec("a.mp4", "Long", 0, 75 * 60, false);
        var warned = HighlightExportService.AnalyzePreflight(
            new[] { longClip }, ExportFormat.VideoMp4_720p, Path.GetTempPath(), ffmpegOverride: "ffmpeg.exe");
        bool warnOk = warned.IsAllowed && !string.IsNullOrWhiteSpace(warned.WarningMessage);

        // 3. Verify normalization args handle vertical/horizontal pad + audio MP3 + audio-in-video canvas
        var vidClip = new HighlightClipSpec("v.mkv", "Vid", 12.5, 25.0, false);
        var audClip = new HighlightClipSpec("a.mp3", "Aud", 5.0, 15.0, true);
        string mp4Args = HighlightExportService.BuildClipNormalizeArgs(vidClip, ExportFormat.VideoMp4_720p, "out.mp4");
        string mp3Args = HighlightExportService.BuildClipNormalizeArgs(audClip, ExportFormat.AudioMp3, "out.mp3");
        string audInVidArgs = HighlightExportService.BuildClipNormalizeArgs(audClip, ExportFormat.VideoMp4_720p, "out2.mp4");

        bool argsOk = mp4Args.Contains("force_original_aspect_ratio=decrease") &&
                      mp4Args.Contains("pad=1280:720") &&
                      mp3Args.Contains("libmp3lame") &&
                      audInVidArgs.Contains("color=c=#141416:s=1280x720");

        // 4. Verify ExportHighlightsDialog instantiates cleanly
        var dlg = new ExportHighlightsDialog(null, null);
        bool dlgOk = dlg is not null;

        return $"FfmpegFound:{ffmpegFound} | HugeExportBlocked:{capBlocksHugeOk} | LongWarning:{warnOk} | NormalizeArgs:{argsOk} | ExportDialog:{dlgOk}";
    }
}
