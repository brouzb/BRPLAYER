using BRPLAYER.Services;

namespace BRPLAYER.Helpers;

public static class Phase4Verifier
{
    public static string RunAllChecks()
    {
        var lines = new List<string>();

        // 1. Run Phase 3 SQLite WAL + Crash Recovery + Progress Math check
        try
        {
            lines.Add("Phase3=" + Phase3Verifier.RunAllChecks());
        }
        catch (Exception ex)
        {
            lines.Add("Phase3=ERROR: " + ex.Message);
        }

        // 2. Run live libmpv-2.dll + Subtitle Vazirmatn + Smart Audio Boost check
        try
        {
            ulong apiVer = MpvNative.mpv_client_api_version();
            uint major = (uint)(apiVer >> 16);
            uint minor = (uint)(apiVer & 0xFFFF);

            using var engine = new MpvEngine();
            engine.Initialize(IntPtr.Zero, headless: true);

            var (autoOk, autoGraph) = engine.SetAudioBoostMode(AudioBoostMode.Auto);
            var (maxOk, _) = engine.SetAudioBoostMode(AudioBoostMode.Max);
            var (offOk, _) = engine.SetAudioBoostMode(AudioBoostMode.Off);
            engine.SetVolume(180);
            engine.SetSpeed(1.5);
            engine.SetSubtitlesVisible(true);

            string fontsDir = SubtitleConfigService.ResolveFontsDirectory();
            int vazirCount = Directory.Exists(fontsDir)
                ? Directory.GetFiles(fontsDir, "Vazirmatn*.ttf").Length
                : 0;

            lines.Add($"Phase4=libmpvAPI:{major}.{minor} | Init:True | AutoBoost:{autoOk} | MaxBoost:{maxOk} | OffBoost:{offOk} | VazirmatnFonts:{vazirCount} | FilterUsed:{(autoGraph.Contains("t=0.015") ? "dynaudnorm+threshold+alimiter" : autoGraph)}");
        }
        catch (Exception ex)
        {
            lines.Add("Phase4=ERROR: " + ex.Message);
        }

        return string.Join(Environment.NewLine, lines);
    }
}
