namespace BRPLAYER.Services;

public enum AudioBoostMode
{
    Off = 0,
    Auto = 1,
    Max = 2
}

/// <summary>
/// Real-time intelligent audio normalization & soft-limiting for quiet university videos.
/// Uses FFmpeg's dynaudnorm (with silence threshold so room hiss isn't amplified) + alimiter
/// to raise quiet voices safely without distortion or pre-scanning files.
/// </summary>
public static class AudioBoostProfile
{
    // Auto mode: lifts quiet speech up to ~8x (+18 dB) while ignoring silence (<0.015) and limiting peaks cleanly.
    private const string AutoFilterGraph =
        "lavfi=[dynaudnorm=f=150:g=15:p=0.92:m=8.0:t=0.015:c=1,alimiter=limit=0.95:attack=5:release=50]";

    // Max mode: aggressive boost up to ~14x (+23 dB) for very quiet laptop/classroom recordings.
    private const string MaxFilterGraph =
        "lavfi=[dynaudnorm=f=120:g=11:p=0.95:m=14.0:t=0.012:c=1,alimiter=limit=0.96:attack=3:release=40]";

    // Safe fallback if a libavfilter build lacks threshold param
    private const string FallbackFilterGraph =
        "lavfi=[dynaudnorm=f=150:g=15:p=0.92:m=8.0,alimiter=limit=0.95]";

    public static string GetDisplayName(AudioBoostMode mode) => mode switch
    {
        AudioBoostMode.Off => "Boost: Off",
        AudioBoostMode.Auto => "Smart Boost",
        AudioBoostMode.Max => "Max Boost",
        _ => "Smart Boost"
    };

    public static AudioBoostMode NextMode(AudioBoostMode current) => current switch
    {
        AudioBoostMode.Off => AudioBoostMode.Auto,
        AudioBoostMode.Auto => AudioBoostMode.Max,
        _ => AudioBoostMode.Off
    };

    public static (bool Success, string AppliedGraph) Apply(IntPtr mpvHandle, AudioBoostMode mode)
    {
        if (mpvHandle == IntPtr.Zero)
            return (false, string.Empty);

        // Allow software volume gain up to 250% on top of dynamic normalization
        MpvNative.SetPropertyString(mpvHandle, "volume-max", "250");

        if (mode == AudioBoostMode.Off)
        {
            int resOff = MpvNative.SetPropertyString(mpvHandle, "af", "");
            return (resOff >= 0, "none");
        }

        string graph = mode == AudioBoostMode.Max ? MaxFilterGraph : AutoFilterGraph;
        int res = MpvNative.SetPropertyString(mpvHandle, "af", graph);
        if (res >= 0)
            return (true, graph);

        int resFallback = MpvNative.SetPropertyString(mpvHandle, "af", FallbackFilterGraph);
        return (resFallback >= 0, resFallback >= 0 ? FallbackFilterGraph : "failed");
    }
}
