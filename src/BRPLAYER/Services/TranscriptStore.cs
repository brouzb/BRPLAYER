using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BRPLAYER.Models;

namespace BRPLAYER.Services;

public sealed class TranscriptStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    private static readonly UTF8Encoding Utf8Bom = new(encoderShouldEmitUTF8Identifier: true);
    private static readonly Regex MultiSpaceRegex = new(@"\s{2,}", RegexOptions.Compiled);
    private static readonly Regex SrtTimingRegex = new(
        @"(\d{1,2}):(\d{2}):(\d{2})[,\.](\d{1,3})\s*-->\s*(\d{1,2}):(\d{2}):(\d{2})[,\.](\d{1,3})",
        RegexOptions.Compiled);

    private readonly object _lock = new();
    private string _transcriptsDir = string.Empty;
    private TranscriptPreferences _prefs = new();

    public void Initialize(string memoryDirectory)
    {
        AsrModelCatalog.Initialize(memoryDirectory);
        lock (_lock)
        {
            _transcriptsDir = Path.Combine(memoryDirectory, "Transcripts");
            Directory.CreateDirectory(_transcriptsDir);
            LoadPreferencesUnsafe();
        }
    }

    public bool AutoTranscribeEnabled
    {
        get { lock (_lock) { return _prefs.AutoTranscribeEnabled; } }
        set
        {
            lock (_lock)
            {
                if (_prefs.AutoTranscribeEnabled == value) return;
                _prefs.AutoTranscribeEnabled = value;
                SavePreferencesUnsafe();
            }
        }
    }

    public string GetCourseLanguage(CoursePlaylist? playlist, MediaItem? currentItem)
    {
        lock (_lock)
        {
            if (playlist is not null &&
                _prefs.CourseLanguages.TryGetValue(playlist.Id, out string? saved) &&
                !string.IsNullOrWhiteSpace(saved))
                return AsrModelCatalog.NormalizeLangCode(saved);
        }
        return ContainsPersianOrArabic($"{playlist?.Name} {currentItem?.Title}") ? "fa" : "en";
    }

    public bool HasExplicitCourseLanguage(string? playlistId)
    {
        if (string.IsNullOrWhiteSpace(playlistId)) return false;
        lock (_lock)
        {
            return _prefs.CourseLanguages.TryGetValue(playlistId, out string? saved) &&
                   !string.IsNullOrWhiteSpace(saved);
        }
    }

    public void SetCourseLanguage(string playlistId, string lang)
    {
        if (string.IsNullOrWhiteSpace(playlistId)) return;
        string norm = AsrModelCatalog.NormalizeLangCode(lang);
        lock (_lock)
        {
            _prefs.CourseLanguages[playlistId] = norm;
            SavePreferencesUnsafe();
        }
    }

    public static bool ContainsPersianOrArabic(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (char c in text)
        {
            if ((c >= '\u0600' && c <= '\u06FF') || (c >= '\uFB50' && c <= '\uFDFF') || (c >= '\uFE70' && c <= '\uFEFF'))
                return true;
        }
        return false;
    }

    public static string GetSiblingSrtPath(string mediaFilePath)
    {
        if (string.IsNullOrWhiteSpace(mediaFilePath)) return string.Empty;
        string? dir = Path.GetDirectoryName(mediaFilePath);
        string nameNoExt = Path.GetFileNameWithoutExtension(mediaFilePath);
        if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(nameNoExt)) return string.Empty;
        return Path.Combine(dir, nameNoExt + ".srt");
    }

    public string ComputeMediaKey(string mediaFilePath, string lang)
    {
        string norm = AsrModelCatalog.NormalizeLangCode(lang);
        string fileName = Path.GetFileName(mediaFilePath).ToLowerInvariant();
        long size = 0;
        try { if (File.Exists(mediaFilePath)) size = new FileInfo(mediaFilePath).Length; } catch { }
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{fileName}|{size}|{norm}"));
        return Convert.ToHexString(hash)[..20].ToLowerInvariant() + "_" + norm;
    }

    public string GetJsonPath(string mediaFilePath, string lang) { EnsureDir(); return Path.Combine(_transcriptsDir, ComputeMediaKey(mediaFilePath, lang) + ".json"); }
    public string GetSrtPath(string mediaFilePath, string lang)  { EnsureDir(); return Path.Combine(_transcriptsDir, ComputeMediaKey(mediaFilePath, lang) + ".srt"); }

    public VideoTranscriptData? TryLoad(string mediaFilePath, string lang)
    {
        if (string.IsNullOrWhiteSpace(mediaFilePath)) return null;
        string path = GetJsonPath(mediaFilePath, lang);
        if (!File.Exists(path)) return null;
        try
        {
            var data = JsonSerializer.Deserialize<VideoTranscriptData>(File.ReadAllText(path, Encoding.UTF8), JsonOpts);
            return data?.Cues is null ? null : data;
        }
        catch { return null; }
    }

    /// <summary>
    /// Single source of truth for locating an existing transcript for a video:
    /// 1) Exact preferred language cache, 2) Any other cached language for this video,
    /// 3) Existing &lt;VideoName&gt;.srt in the video's folder (auto-parsed and cached without overwriting).
    /// </summary>
    public VideoTranscriptData? TryLoadPreferredOrFallback(string mediaFilePath, string preferredLang, out string resolvedSrtPath)
    {
        resolvedSrtPath = string.Empty;
        if (string.IsNullOrWhiteSpace(mediaFilePath)) return null;

        string normPref = AsrModelCatalog.NormalizeLangCode(preferredLang);
        var primary = TryLoad(mediaFilePath, normPref);
        if (primary is not null && (primary.Cues.Count > 0 || primary.IsComplete))
        {
            string sibling = GetSiblingSrtPath(mediaFilePath);
            resolvedSrtPath = File.Exists(sibling) ? sibling : GetSrtPath(mediaFilePath, normPref);
            if (!File.Exists(resolvedSrtPath) && primary.Cues.Count > 0) WriteSrtAtomic(resolvedSrtPath, primary.Cues);
            return primary;
        }

        // Check any other language already cached for this exact file
        foreach (var opt in AsrModelCatalog.AllUniqueLanguages)
        {
            if (string.Equals(opt.Code, normPref, StringComparison.OrdinalIgnoreCase)) continue;
            var alt = TryLoad(mediaFilePath, opt.Code);
            if (alt is not null && (alt.Cues.Count > 0 || alt.IsComplete))
            {
                string sibling = GetSiblingSrtPath(mediaFilePath);
                resolvedSrtPath = File.Exists(sibling) ? sibling : GetSrtPath(mediaFilePath, opt.Code);
                if (!File.Exists(resolvedSrtPath) && alt.Cues.Count > 0) WriteSrtAtomic(resolvedSrtPath, alt.Cues);
                return alt;
            }
        }

        // Check for an existing <VideoName>.srt directly in the video folder
        var imported = TryImportFromSiblingSrt(mediaFilePath, normPref, out string siblingPath);
        if (imported is not null)
        {
            resolvedSrtPath = siblingPath;
            return imported;
        }

        return null;
    }

    public bool HasCompleteTranscript(string mediaFilePath, string preferredLang)
    {
        var data = TryLoadPreferredOrFallback(mediaFilePath, preferredLang, out _);
        return data is not null && data.IsComplete;
    }

    private VideoTranscriptData? TryImportFromSiblingSrt(string mediaFilePath, string fallbackLang, out string siblingPath)
    {
        siblingPath = GetSiblingSrtPath(mediaFilePath);
        if (string.IsNullOrWhiteSpace(siblingPath) || !File.Exists(siblingPath))
            return null;

        try
        {
            string raw = File.ReadAllText(siblingPath, Encoding.UTF8);
            var cues = ParseSrtToCues(raw, out bool hasPersian);
            if (cues.Count == 0) return null;

            string detectedLang = hasPersian ? "fa" : fallbackLang;
            long fileSize = 0;
            try { if (File.Exists(mediaFilePath)) fileSize = new FileInfo(mediaFilePath).Length; } catch { }

            var data = new VideoTranscriptData
            {
                MediaFileName = Path.GetFileName(mediaFilePath),
                MediaTitle = Path.GetFileNameWithoutExtension(mediaFilePath),
                Language = detectedLang,
                FileSizeBytes = fileSize,
                IsComplete = true,
                UpdatedUtc = DateTime.UtcNow,
                Cues = cues
            };

            // Cache JSON only (do not modify the existing sibling .srt file)
            EnsureDir();
            string jsonPath = GetJsonPath(mediaFilePath, detectedLang);
            string tmp = jsonPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(data, JsonOpts), Encoding.UTF8);
            File.Move(tmp, jsonPath, overwrite: true);

            return data;
        }
        catch
        {
            return null;
        }
    }

    private static List<TranscriptCue> ParseSrtToCues(string content, out bool hasPersian)
    {
        hasPersian = false;
        var cues = new List<TranscriptCue>();
        if (string.IsNullOrWhiteSpace(content)) return cues;

        string normalized = content.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] blocks = Regex.Split(normalized.Trim(), @"\n\s*\n");
        int idx = 0;

        foreach (string block in blocks)
        {
            string[] lines = block.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length < 2) continue;

            int timingLineIdx = -1;
            Match? match = null;
            for (int i = 0; i < Math.Min(lines.Length, 3); i++)
            {
                var m = SrtTimingRegex.Match(lines[i]);
                if (m.Success)
                {
                    timingLineIdx = i;
                    match = m;
                    break;
                }
            }
            if (timingLineIdx < 0 || match is null || timingLineIdx + 1 >= lines.Length) continue;

            double start = ParseSrtMatchTime(match, 1);
            double end   = ParseSrtMatchTime(match, 5);

            var textSb = new StringBuilder();
            for (int i = timingLineIdx + 1; i < lines.Length; i++)
            {
                string part = lines[i].Replace("\u200F", "").Trim();
                if (string.IsNullOrEmpty(part)) continue;
                if (textSb.Length > 0) textSb.Append(' ');
                textSb.Append(part);
            }

            string text = MultiSpaceRegex.Replace(textSb.ToString().Trim(), " ");
            if (string.IsNullOrEmpty(text)) continue;

            bool rtl = ContainsPersianOrArabic(text);
            if (rtl) hasPersian = true;

            cues.Add(new TranscriptCue
            {
                Index = idx++,
                StartSeconds = start,
                EndSeconds = Math.Max(start + 0.35, end),
                Text = text,
                IsRtl = rtl
            });
        }
        return cues;
    }

    private static double ParseSrtMatchTime(Match m, int groupOffset)
    {
        int h = int.Parse(m.Groups[groupOffset].Value, CultureInfo.InvariantCulture);
        int min = int.Parse(m.Groups[groupOffset + 1].Value, CultureInfo.InvariantCulture);
        int sec = int.Parse(m.Groups[groupOffset + 2].Value, CultureInfo.InvariantCulture);
        string msRaw = m.Groups[groupOffset + 3].Value.PadRight(3, '0');
        int ms = int.Parse(msRaw[..3], CultureInfo.InvariantCulture);
        return h * 3600.0 + min * 60.0 + sec + ms / 1000.0;
    }

    public string SaveTranscriptAndSrt(VideoTranscriptData data, string mediaFilePath)
    {
        EnsureDir();
        string jsonPath = GetJsonPath(mediaFilePath, data.Language);
        string cacheSrtPath = GetSrtPath(mediaFilePath, data.Language);

        data.UpdatedUtc = DateTime.UtcNow;
        if (data.Cues.Count > 0)
            WriteSrtAtomic(cacheSrtPath, data.Cues);

        string tmp = jsonPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(data, JsonOpts), Encoding.UTF8);
        File.Move(tmp, jsonPath, overwrite: true);

        if (data.IsComplete && data.Cues.Count > 0)
        {
            string siblingSrt = GetSiblingSrtPath(mediaFilePath);
            if (!string.IsNullOrWhiteSpace(siblingSrt))
            {
                try
                {
                    WriteSrtAtomic(siblingSrt, data.Cues);
                    return siblingSrt;
                }
                catch { }
            }
        }

        return cacheSrtPath;
    }

    public static void WriteSrtAtomic(string srtPath, IReadOnlyList<TranscriptCue> cues)
    {
        var valid = new List<TranscriptCue>(cues.Count);
        foreach (var c in cues)
        {
            if (!string.IsNullOrWhiteSpace(c.Text)) valid.Add(c);
        }

        var sb = new StringBuilder(valid.Count * 110);
        int seq = 1;
        double prevEnd = 0.0;

        for (int i = 0; i < valid.Count; i++)
        {
            var c = valid[i];
            string cleanText = MultiSpaceRegex.Replace(c.Text.Replace('\r', ' ').Replace('\n', ' ').Trim(), " ");
            if (string.IsNullOrEmpty(cleanText)) continue;

            double start = Math.Max(0.0, c.StartSeconds);
            if (i > 0 && start < prevEnd + 0.04)
                start = prevEnd + 0.04;

            double naturalMin = Math.Clamp(cleanText.Length / 18.0, 1.05, 3.2);
            double end = Math.Max(c.EndSeconds + 0.12, start + naturalMin);
            end = Math.Min(end, start + 6.2);

            if (i + 1 < valid.Count)
            {
                double nextStart = Math.Max(0.0, valid[i + 1].StartSeconds);
                if (nextStart > start + 0.35)
                    end = Math.Min(end, nextStart - 0.04);
            }

            if (end <= start + 0.25)
                end = start + 0.35;

            prevEnd = end;

            string wrapped = WrapProfessionalSubtitle(cleanText, c.IsRtl ? 44 : 42, c.IsRtl);

            sb.Append(seq++).Append("\r\n");
            sb.Append(FormatSrtTime(start)).Append(" --> ").Append(FormatSrtTime(end)).Append("\r\n");
            sb.Append(wrapped).Append("\r\n\r\n");
        }

        string? dir = Path.GetDirectoryName(srtPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = srtPath + ".tmp";
        File.WriteAllText(tmp, sb.ToString(), Utf8Bom);
        File.Move(tmp, srtPath, overwrite: true);
    }

    public static string FormatVideoForAi(string title, IReadOnlyList<TranscriptCue> cues, bool includeTimestamps = false)
    {
        var sb = new StringBuilder(cues.Count * 80);
        if (includeTimestamps)
        {
            sb.Append("# ").AppendLine(title).AppendLine();
            foreach (var c in cues)
            {
                if (!string.IsNullOrWhiteSpace(c.Text))
                    sb.Append('[').Append(c.TimeText).Append("] ").AppendLine(c.Text.Trim());
            }
        }
        else
        {
            sb.Append("# ").AppendLine(title).AppendLine();
            double lastEnd = -1;
            int paragraphChars = 0;
            foreach (var c in cues)
            {
                string t = c.Text.Trim();
                if (string.IsNullOrWhiteSpace(t)) continue;

                bool pauseBreak = lastEnd >= 0 && (c.StartSeconds - lastEnd > 2.4);
                bool lengthBreak = paragraphChars >= 420 && t.Length > 0;
                if (lastEnd >= 0 && (pauseBreak || lengthBreak))
                {
                    sb.AppendLine().AppendLine();
                    paragraphChars = 0;
                }
                else if (lastEnd >= 0)
                {
                    sb.Append(' ');
                }

                sb.Append(t);
                paragraphChars += t.Length;
                lastEnd = c.EndSeconds;
            }
            sb.AppendLine();
        }
        return sb.ToString().Trim();
    }

    public string FormatCourseForAi(CoursePlaylist playlist, string preferredLang, bool includeTimestamps, out int transcribedCount, out int totalCount)
    {
        totalCount = playlist.Items.Count;
        transcribedCount = 0;
        var body = new StringBuilder(8192);

        for (int i = 0; i < playlist.Items.Count; i++)
        {
            var item = playlist.Items[i];
            var data = TryLoadPreferredOrFallback(item.FilePath, preferredLang, out _);
            if (data is null || data.Cues.Count == 0) continue;

            transcribedCount++;
            body.Append("## ").Append((i + 1).ToString("D2", CultureInfo.InvariantCulture)).Append(" - ").AppendLine(item.Title);
            if (includeTimestamps)
            {
                foreach (var c in data.Cues)
                {
                    if (!string.IsNullOrWhiteSpace(c.Text))
                        body.Append('[').Append(c.TimeText).Append("] ").AppendLine(c.Text.Trim());
                }
            }
            else
            {
                double lastEnd = -1;
                int paragraphChars = 0;
                foreach (var c in data.Cues)
                {
                    string t = c.Text.Trim();
                    if (string.IsNullOrWhiteSpace(t)) continue;

                    if (lastEnd >= 0 && (c.StartSeconds - lastEnd > 2.4 || paragraphChars >= 420))
                    {
                        body.AppendLine().AppendLine();
                        paragraphChars = 0;
                    }
                    else if (lastEnd >= 0)
                    {
                        body.Append(' ');
                    }

                    body.Append(t);
                    paragraphChars += t.Length;
                    lastEnd = c.EndSeconds;
                }
                body.AppendLine();
            }
            body.AppendLine();
        }

        if (transcribedCount == 0) return string.Empty;
        return $"# Course: {playlist.Name}\r\nLessons included: {transcribedCount} / {totalCount}\r\n\r\n{body}".Trim();
    }

    public int CountTranscribedLessons(CoursePlaylist? playlist, string preferredLang)
    {
        if (playlist is null) return 0;
        int count = 0;
        foreach (var item in playlist.Items)
        {
            if (HasCompleteTranscript(item.FilePath, preferredLang)) count++;
        }
        return count;
    }

    private static string FormatSrtTime(double seconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0.0, seconds));
        return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00},{3:000}",
            (int)ts.TotalHours, ts.Minutes, ts.Seconds, ts.Milliseconds);
    }

    private static string WrapProfessionalSubtitle(string text, int maxLineChars, bool isRtl)
    {
        const string rlm = "\u200F";
        if (text.Length <= maxLineChars)
            return isRtl ? rlm + text : text;

        int mid = text.Length / 2;
        int bestSplit = -1;
        int bestScore = int.MaxValue;

        for (int i = 8; i < text.Length - 6; i++)
        {
            if (text[i] != ' ') continue;
            int leftLen = i;
            int rightLen = text.Length - i - 1;
            if (leftLen > maxLineChars + 8 || rightLen > maxLineChars + 8) continue;

            int score = Math.Abs(i - mid);
            char prev = text[i - 1];
            if (prev is ',' or '،' or '.' or '؛' or ':' or '?' or '؟')
                score = Math.Max(0, score - 6);

            if (score < bestScore)
            {
                bestScore = score;
                bestSplit = i;
            }
        }

        if (bestSplit > 0)
        {
            string line1 = text[..bestSplit].TrimEnd();
            string line2 = text[(bestSplit + 1)..].TrimStart();
            if (isRtl)
                return rlm + line1 + "\r\n" + rlm + line2;
            return line1 + "\r\n" + line2;
        }

        return isRtl ? rlm + text : text;
    }

    private void EnsureDir()
    {
        if (string.IsNullOrWhiteSpace(_transcriptsDir))
            _transcriptsDir = Path.Combine(AppContext.BaseDirectory, "Memory", "Transcripts");
        Directory.CreateDirectory(_transcriptsDir);
    }

    private void LoadPreferencesUnsafe()
    {
        try
        {
            string p = Path.Combine(_transcriptsDir, "prefs.json");
            if (File.Exists(p))
            {
                var loaded = JsonSerializer.Deserialize<TranscriptPreferences>(File.ReadAllText(p, Encoding.UTF8), JsonOpts);
                if (loaded is not null) _prefs = loaded;
            }
        }
        catch { }
    }

    private void SavePreferencesUnsafe()
    {
        try
        {
            EnsureDir();
            string p = Path.Combine(_transcriptsDir, "prefs.json");
            string tmp = p + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_prefs, JsonOpts), Encoding.UTF8);
            File.Move(tmp, p, overwrite: true);
        }
        catch { }
    }
}

