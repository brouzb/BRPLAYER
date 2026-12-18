namespace BRPLAYER.Helpers;

public static class MediaFormats
{
    public static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".mpeg", ".mpg", ".m4v",
        ".mov", ".webm", ".wmv", ".ts", ".m2ts", ".flv", ".3gp"
    };

    public static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".wav", ".flac", ".m4a", ".aac", ".ogg", ".opus", ".wma"
    };

    public static readonly HashSet<string> SubtitleExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".srt", ".ass", ".ssa", ".vtt", ".sub"
    };

    public static bool IsSupportedMedia(string filePath)
    {
        string ext = Path.GetExtension(filePath);
        return !string.IsNullOrEmpty(ext) &&
               (VideoExtensions.Contains(ext) || AudioExtensions.Contains(ext));
    }

    public static bool IsAudioOnly(string filePath)
    {
        string ext = Path.GetExtension(filePath);
        return !string.IsNullOrEmpty(ext) && AudioExtensions.Contains(ext);
    }

    public static bool IsSubtitleFile(string filePath)
    {
        string ext = Path.GetExtension(filePath);
        return !string.IsNullOrEmpty(ext) && SubtitleExtensions.Contains(ext);
    }

    /// <summary>
    /// Finds external subtitle files matching a video's filename (including .fa.srt / .per.srt variants).
    /// Prioritizes Persian subtitles when multiple matches exist.
    /// </summary>
    public static List<string> FindMatchingSubtitles(string mediaFilePath)
    {
        var results = new List<string>();
        try
        {
            string? dir = Path.GetDirectoryName(mediaFilePath);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                return results;

            string baseName = Path.GetFileNameWithoutExtension(mediaFilePath);
            foreach (string candidate in Directory.EnumerateFiles(dir))
            {
                if (!IsSubtitleFile(candidate)) continue;
                string subBase = Path.GetFileNameWithoutExtension(candidate);
                if (subBase.Equals(baseName, StringComparison.OrdinalIgnoreCase) ||
                    subBase.StartsWith(baseName + ".", StringComparison.OrdinalIgnoreCase) ||
                    subBase.StartsWith(baseName + "_", StringComparison.OrdinalIgnoreCase) ||
                    subBase.StartsWith(baseName + " ", StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(candidate);
                }
            }

            results.Sort((a, b) =>
            {
                int pa = GetSubtitlePriority(a);
                int pb = GetSubtitlePriority(b);
                int cmp = pb.CompareTo(pa);
                return cmp != 0 ? cmp : NaturalSortComparer.Instance.Compare(a, b);
            });
        }
        catch
        {
            // Directory inaccessible; ignore gracefully.
        }
        return results;
    }

    private static int GetSubtitlePriority(string path)
    {
        string name = Path.GetFileName(path).ToLowerInvariant();
        if (name.Contains(".fa.") || name.Contains(".per.") || name.Contains("persian") || name.Contains("farsi"))
            return 3;
        if (name.EndsWith(".srt", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".ass", StringComparison.OrdinalIgnoreCase))
            return 2;
        return 1;
    }
}
