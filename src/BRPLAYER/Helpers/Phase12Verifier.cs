using System.Text;
using BRPLAYER.Services;

namespace BRPLAYER.Helpers;

public static class Phase12Verifier
{
    public static string RunAllChecks()
    {
        string wavPath = Path.Combine(Path.GetTempPath(), $"BRPLAYER_SeekTest_{Guid.NewGuid():N}.wav");
        try
        {
            CreateSilentWav(wavPath, durationSeconds: 10);

            using var loadedEvent = new ManualResetEventSlim(false);
            using var engine = new MpvEngine();
            engine.MediaLoaded += () => loadedEvent.Set();
            engine.Initialize(IntPtr.Zero, headless: true, startEventLoop: true);

            // 1. Test auto-resume seek on load (start at 3.5s)
            engine.LoadMedia(wavPath, startPositionSeconds: 3.5, autoPlay: false);
            bool loaded = loadedEvent.Wait(TimeSpan.FromSeconds(5));
            Thread.Sleep(250);
            double dur = engine.GetCurrentDuration();
            double posAfterResume = engine.GetCurrentPosition();
            bool resumeOk = loaded && dur >= 9.5 && posAfterResume >= 2.8 && posAfterResume <= 4.5;

            // 2. Test SeekAbsolute to 7.2s (like clicking the middle of the seek bar)
            var (absOk, absErr) = engine.SeekAbsolute(7.2);
            Thread.Sleep(250);
            double posAfterAbs = engine.GetCurrentPosition();
            bool absMoved = absOk && posAfterAbs >= 6.5 && posAfterAbs <= 8.0;

            // 3. Test SeekRelative (-3.0s -> ~4.2s)
            var (relOk, relErr) = engine.SeekRelative(-3.0);
            Thread.Sleep(250);
            double posAfterRel = engine.GetCurrentPosition();
            bool relMoved = relOk && posAfterRel >= 3.2 && posAfterRel <= 5.2;

            return $"Loaded:{loaded} (Dur:{dur:0.0}s) | ResumeSeek3.5s:{resumeOk} (Pos:{posAfterResume:0.1}s) | ClickSeek7.2s:{absMoved} (Pos:{posAfterAbs:0.1}s{(string.IsNullOrEmpty(absErr) ? "" : ", Err:" + absErr)}) | RelSeek-3s:{relMoved} (Pos:{posAfterRel:0.1}s{(string.IsNullOrEmpty(relErr) ? "" : ", Err:" + relErr)})";
        }
        finally
        {
            try { if (File.Exists(wavPath)) File.Delete(wavPath); } catch { }
        }
    }

    private static void CreateSilentWav(string path, int durationSeconds)
    {
        const int sampleRate = 8000;
        const short channels = 1;
        const short bitsPerSample = 16;
        int dataSize = sampleRate * durationSeconds * channels * (bitsPerSample / 8);

        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs, Encoding.ASCII);
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataSize);
        bw.Write(Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write(channels);
        bw.Write(sampleRate);
        bw.Write(sampleRate * channels * (bitsPerSample / 8));
        bw.Write((short)(channels * (bitsPerSample / 8)));
        bw.Write(bitsPerSample);
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(dataSize);
        bw.Write(new byte[dataSize]);
    }
}
