using System.Globalization;

namespace BRPLAYER.Services;

public enum AudioEqPreset
{
    Off = 0,
    WarmSoften = 1,
    ClearSpeech = 2
}

public readonly record struct AudioEnhancerSettings(
    bool NoiseReduction,
    AudioEqPreset EqPreset,
    double PitchSemitones)
{
    public static AudioEnhancerSettings Default { get; } = new(false, AudioEqPreset.Off, 0.0);

    public bool IsAnyActive =>
        NoiseReduction || EqPreset != AudioEqPreset.Off || Math.Abs(PitchSemitones) >= 0.05;
}

/// <summary>
/// Lightweight, zero-dependency real-time Audio Enhancer built purely on libmpv's native `af` (libavfilter) chain.
/// Combines Noise Reduction (RNNoise arnndn with graceful afftdn fallback), Voice Softener/EQ presets,
/// subtle speed-preserving Pitch Shift (rubberband), and BRPLAYER's existing Dynamic Audio Boost into one live graph.
/// </summary>
public static class AudioEnhancerProfile
{
    private const string BoostAutoFilters =
        "dynaudnorm=f=150:g=15:p=0.92:m=8.0:t=0.015:c=1,alimiter=limit=0.95:attack=5:release=50";

    private const string BoostMaxFilters =
        "dynaudnorm=f=120:g=11:p=0.95:m=14.0:t=0.012:c=1,alimiter=limit=0.96:attack=3:release=40";

    private const string BoostFallbackFilters =
        "dynaudnorm=f=150:g=15:p=0.92:m=8.0,alimiter=limit=0.95";

    // Reduces harsh nasal 2.5–4 kHz and sharp sibilance 6–8 kHz, gently adds warmth around 180–220 Hz
    private const string EqWarmSoftenFilters =
        "equalizer=f=200:t=q:w=1.1:g=2.5,equalizer=f=3200:t=q:w=1.2:g=-4.5,equalizer=f=7000:t=q:w=1.5:g=-4.0";

    // Highpass at 100Hz + gentle vocal presence boost for muffled recordings
    private const string EqClearSpeechFilters =
        "highpass=f=100,equalizer=f=2600:t=q:w=1.2:g=2.5,equalizer=f=4500:t=q:w=1.4:g=1.5";

    private const string NoiseFallbackFilter = "afftdn=nf=-25";

    public static string? ResolveRnnoiseModelPath()
    {
        string baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "Native", "Models", "rnnoise.rnnn"),
            Path.Combine(baseDir, "Models", "rnnoise.rnnn"),
            Path.Combine(baseDir, "rnnoise.rnnn")
        };

        foreach (string c in candidates)
        {
            if (File.Exists(c))
                return Path.GetFullPath(c);
        }
        return null;
    }

    public static string EscapeFilterPathForWindows(string fullPath)
    {
        // libavfilter filtergraph escaping on Windows:
        // Use forward slashes and escape drive colon + single quotes inside single-quoted option value.
        string normalized = fullPath.Replace('\\', '/');
        return normalized
            .Replace("'", "\\'")
            .Replace(":", "\\:");
    }

    public static string BuildFilterGraph(
        AudioBoostMode boostMode,
        AudioEnhancerSettings settings,
        bool preferRnnoise,
        bool useBoostFallback,
        out bool usingRnnoise)
    {
        usingRnnoise = false;
        var filters = new List<string>(6);

        // 1. Noise Reduction FIRST (so subsequent EQ / Boost never amplifies room hiss)
        if (settings.NoiseReduction)
        {
            string? modelPath = preferRnnoise ? ResolveRnnoiseModelPath() : null;
            if (!string.IsNullOrWhiteSpace(modelPath))
            {
                string escaped = EscapeFilterPathForWindows(modelPath);
                filters.Add($"arnndn=m='{escaped}'");
                usingRnnoise = true;
            }
            else
            {
                filters.Add(NoiseFallbackFilter);
            }
        }

        // 2. Voice Softener / EQ Presets
        if (settings.EqPreset == AudioEqPreset.WarmSoften)
            filters.Add(EqWarmSoftenFilters);
        else if (settings.EqPreset == AudioEqPreset.ClearSpeech)
            filters.Add(EqClearSpeechFilters);

        // 3. Subtle Pitch Shift without altering playback speed: scale = 2^(semitones / 12)
        double semitones = Math.Clamp(settings.PitchSemitones, -4.0, 4.0);
        if (Math.Abs(semitones) >= 0.05)
        {
            double pitchScale = Math.Pow(2.0, semitones / 12.0);
            string scaleStr = pitchScale.ToString("0.0000", CultureInfo.InvariantCulture);
            filters.Add($"rubberband=pitch={scaleStr}");
        }

        // 4. Existing Dynamic Audio Boost (runs cleanly at the end of the chain)
        if (boostMode != AudioBoostMode.Off)
        {
            string boostGraph = useBoostFallback
                ? BoostFallbackFilters
                : (boostMode == AudioBoostMode.Max ? BoostMaxFilters : BoostAutoFilters);
            filters.Add(boostGraph);
        }

        if (filters.Count == 0)
            return string.Empty;

        return $"lavfi=[{string.Join(",", filters)}]";
    }

    public static (bool Success, string AppliedGraph, bool UsedRnnoise) Apply(
        IntPtr mpvHandle,
        AudioBoostMode boostMode,
        AudioEnhancerSettings settings)
    {
        if (mpvHandle == IntPtr.Zero)
            return (false, string.Empty, false);

        MpvNative.SetPropertyString(mpvHandle, "volume-max", "250");

        string graph = BuildFilterGraph(boostMode, settings, preferRnnoise: true, useBoostFallback: false, out bool usedRnnoise);
        int res = MpvNative.SetPropertyString(mpvHandle, "af", graph);
        if (res >= 0)
            return (true, string.IsNullOrEmpty(graph) ? "none" : graph, usedRnnoise);

        // Graceful fallback 1: if arnndn failed, retry with afftdn=nf=-25
        if (usedRnnoise)
        {
            string fbGraph = BuildFilterGraph(boostMode, settings, preferRnnoise: false, useBoostFallback: false, out _);
            int resFb = MpvNative.SetPropertyString(mpvHandle, "af", fbGraph);
            if (resFb >= 0)
                return (true, fbGraph, false);
        }

        // Graceful fallback 2: simpler dynaudnorm + afftdn
        string safeGraph = BuildFilterGraph(boostMode, settings, preferRnnoise: false, useBoostFallback: true, out _);
        int resSafe = MpvNative.SetPropertyString(mpvHandle, "af", safeGraph);
        return (resSafe >= 0, resSafe >= 0 ? safeGraph : "failed", false);
    }

    public static string GetEqDisplayName(AudioEqPreset preset) => preset switch
    {
        AudioEqPreset.WarmSoften => "Warm / Soften",
        AudioEqPreset.ClearSpeech => "Clear Speech",
        _ => "Off"
    };
}
