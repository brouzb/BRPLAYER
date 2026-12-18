using BRPLAYER.Helpers;

namespace BRPLAYER.Services;

/// <summary>
/// Configures libmpv/libass for crisp offline Persian & English subtitle rendering
/// using the bundled Vazirmatn font family and automatic UTF-8 / Windows-1256 detection.
/// </summary>
public static class SubtitleConfigService
{
    public static string ResolveFontsDirectory()
    {
        string besideExe = Path.Combine(AppContext.BaseDirectory, "Fonts");
        if (Directory.Exists(besideExe))
            return besideExe;

        DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 6 && dir is not null; i++)
        {
            string candidate = Path.Combine(dir.FullName, "Assets", "Fonts");
            if (Directory.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        return besideExe;
    }

    public static void ApplyStartupOptions(IntPtr mpvHandle)
    {
        if (mpvHandle == IntPtr.Zero) return;

        string fontsDir = ResolveFontsDirectory();
        if (Directory.Exists(fontsDir))
        {
            MpvNative.SetOptionString(mpvHandle, "sub-fonts-dir", fontsDir);
            MpvNative.SetOptionString(mpvHandle, "osd-fonts-dir", fontsDir);
        }

        // Persian & English typography via Vazirmatn
        MpvNative.SetOptionString(mpvHandle, "sub-font", "Vazirmatn");
        MpvNative.SetOptionString(mpvHandle, "osd-font", "Vazirmatn");
        MpvNative.SetOptionString(mpvHandle, "sub-font-size", "42");
        MpvNative.SetOptionString(mpvHandle, "sub-color", "#FFF5F5F7");
        MpvNative.SetOptionString(mpvHandle, "sub-border-color", "#E0000000");
        MpvNative.SetOptionString(mpvHandle, "sub-border-size", "2.4");
        MpvNative.SetOptionString(mpvHandle, "sub-shadow-color", "#80000000");
        MpvNative.SetOptionString(mpvHandle, "sub-shadow-offset", "1.2");
        MpvNative.SetOptionString(mpvHandle, "sub-margin-y", "34");
        MpvNative.SetOptionString(mpvHandle, "sub-spacing", "0");

        // Auto-detect UTF-8 first, fallback seamlessly to Persian Windows-1256 (cp1256)
        MpvNative.SetOptionString(mpvHandle, "sub-codepage", "utf8:cp1256");

        // Auto-load nearby subtitle files and prefer Persian then English
        MpvNative.SetOptionString(mpvHandle, "sub-auto", "fuzzy");
        MpvNative.SetOptionString(mpvHandle, "slang", "fa,per,fas,en,eng");
        MpvNative.SetOptionString(mpvHandle, "sub-fix-timing", "yes");
        MpvNative.SetOptionString(mpvHandle, "sub-ass-override", "scale");
        MpvNative.SetOptionString(mpvHandle, "embeddedfonts", "yes");
    }

    public static void AttachMatchingExternalSubtitles(IntPtr mpvHandle, string mediaFilePath)
    {
        if (mpvHandle == IntPtr.Zero || string.IsNullOrWhiteSpace(mediaFilePath))
            return;

        var matches = MediaFormats.FindMatchingSubtitles(mediaFilePath);
        for (int i = 0; i < matches.Count; i++)
        {
            string flag = i == 0 ? "select" : "auto";
            MpvNative.Command(mpvHandle, "sub-add", matches[i], flag);
        }
    }
}
