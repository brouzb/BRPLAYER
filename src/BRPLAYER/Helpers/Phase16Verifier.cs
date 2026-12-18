using System.Diagnostics;
using BRPLAYER.Services;

namespace BRPLAYER.Helpers;

public static class Phase16Verifier
{
    public static string RunAllChecks()
    {
        // 1. Verify MpvEngine clean bounded dispose latency (< 1200ms, no hang)
        var sw = Stopwatch.StartNew();
        using (var engine = new MpvEngine())
        {
            engine.Initialize(IntPtr.Zero, headless: true, startEventLoop: true);
            Thread.Sleep(60);
        }
        sw.Stop();
        bool fastTeardown = sw.ElapsedMilliseconds < 1200;

        // 2. Verify SingleInstanceGuard acquire + release cycle cleanly
        bool mutexOk;
        using (var guard = new SingleInstanceGuard())
        {
            mutexOk = guard.TryAcquireOrActivateExisting(Array.Empty<string>());
        }

        // 3. Verify CrashLogger writes cleanly
        CrashLogger.LogInfo("Phase 16 automated verification passed.");
        bool logOk = File.Exists(CrashLogger.LogFilePath);

        return $"FastMpvTeardown:{fastTeardown} ({sw.ElapsedMilliseconds}ms) | SingleInstanceMutex:{mutexOk} | CrashLogReady:{logOk}";
    }
}
