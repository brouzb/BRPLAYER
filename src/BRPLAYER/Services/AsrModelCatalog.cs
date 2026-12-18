using System.IO;
using System.IO.Compression;
using System.Net.Http;

namespace BRPLAYER.Services;

public sealed record AsrLanguageOption(
    string Code,
    string NativeName,
    string EnglishName,
    bool IsRtl = false)
{
    public string MenuLabel => string.Equals(NativeName, EnglishName, StringComparison.OrdinalIgnoreCase)
        ? $"{EnglishName} ({Code.ToUpperInvariant()})"
        : $"{NativeName} ({EnglishName})";
}

public sealed record AsrModelPackSpec(
    string Id,
    string FileNameGz,
    string Title,
    string Subtitle,
    double SizeMb,
    IReadOnlyList<AsrLanguageOption> Languages)
{
    public string FileNameUncompressed => $"{Id}.tzf";
    public string DownloadUrl => $"https://raw.githubusercontent.com/dkaraush/tinyasr/main/models/{FileNameGz}";
}

/// <summary>
/// Manages on-demand tinyasr speech recognition language packs (19 languages across 11 compact ~30 MB packs).
/// Downloaded packs are stored in Memory\Models\ so the base app stays tiny and packs persist across updates.
/// </summary>
public static class AsrModelCatalog
{
    private static readonly HttpClient SharedHttp = new()
    {
        Timeout = TimeSpan.FromMinutes(10)
    };

    private static string _userModelsDir = Path.Combine(AppContext.BaseDirectory, "Memory", "Models");

    public static string UserModelsDirectory => _userModelsDir;

    public static void Initialize(string memoryDirectory)
    {
        if (string.IsNullOrWhiteSpace(memoryDirectory)) return;
        _userModelsDir = Path.Combine(memoryDirectory, "Models");
        try { Directory.CreateDirectory(_userModelsDir); } catch { }
    }

    public static IReadOnlyList<AsrModelPackSpec> Packs { get; } = new[]
    {
        new AsrModelPackSpec("en-fa", "en-fa.tzf.gz", "Persian & English", "فارسی • English", 28.7, new[]
        {
            new AsrLanguageOption("fa", "فارسی", "Persian", IsRtl: true),
            new AsrLanguageOption("en", "English", "English")
        }),
        new AsrModelPackSpec("ar", "ar.tzf.gz", "Arabic", "العربية", 29.8, new[]
        {
            new AsrLanguageOption("ar", "العربية", "Arabic", IsRtl: true)
        }),
        new AsrModelPackSpec("tr-az", "tr-az.tzf.gz", "Turkish & Azerbaijani", "Türkçe • Azərbaycanca", 29.9, new[]
        {
            new AsrLanguageOption("tr", "Türkçe", "Turkish"),
            new AsrLanguageOption("az", "Azərbaycanca", "Azerbaijani")
        }),
        new AsrModelPackSpec("fr-de", "fr-de.tzf.gz", "French & German", "Français • Deutsch", 30.8, new[]
        {
            new AsrLanguageOption("fr", "Français", "French"),
            new AsrLanguageOption("de", "Deutsch", "German")
        }),
        new AsrModelPackSpec("en-es-it-pt", "en-es-it-pt.tzf.gz", "Spanish, Italian & Portuguese", "Español • Italiano • Português • English", 30.7, new[]
        {
            new AsrLanguageOption("es", "Español", "Spanish"),
            new AsrLanguageOption("it", "Italiano", "Italian"),
            new AsrLanguageOption("pt", "Português", "Portuguese"),
            new AsrLanguageOption("en", "English", "English")
        }),
        new AsrModelPackSpec("en-ru-uk", "en-ru-uk.tzf.gz", "Russian & Ukrainian", "Русский • Українська • English", 31.9, new[]
        {
            new AsrLanguageOption("ru", "Русский", "Russian"),
            new AsrLanguageOption("uk", "Українська", "Ukrainian"),
            new AsrLanguageOption("en", "English", "English")
        }),
        new AsrModelPackSpec("zh", "zh.tzf.gz", "Chinese", "中文 (简体 / 繁體)", 35.5, new[]
        {
            new AsrLanguageOption("zh", "中文", "Chinese")
        }),
        new AsrModelPackSpec("hi-mr-ur", "hi-mr-ur.tzf.gz", "Hindi, Marathi & Urdu", "हिन्दी • मराठी • اردو", 30.4, new[]
        {
            new AsrLanguageOption("hi", "हिन्दी", "Hindi"),
            new AsrLanguageOption("mr", "मराठी", "Marathi"),
            new AsrLanguageOption("ur", "اردو", "Urdu", IsRtl: true)
        }),
        new AsrModelPackSpec("id-ms", "id-ms.tzf.gz", "Indonesian & Malay", "Bahasa Indonesia • Melayu", 29.9, new[]
        {
            new AsrLanguageOption("id", "Indonesia", "Indonesian"),
            new AsrLanguageOption("ms", "Melayu", "Malay")
        }),
        new AsrModelPackSpec("uz", "uz.tzf.gz", "Uzbek", "Oʻzbekcha", 32.6, new[]
        {
            new AsrLanguageOption("uz", "Oʻzbek", "Uzbek")
        }),
        new AsrModelPackSpec("en-km", "en-km.tzf.gz", "Khmer & English", "ភាសាខ្មែរ • English", 28.7, new[]
        {
            new AsrLanguageOption("km", "ខ្មែរ", "Khmer"),
            new AsrLanguageOption("en", "English", "English")
        })
    };

    public static IReadOnlyList<AsrLanguageOption> AllUniqueLanguages { get; } = BuildUniqueLanguages();

    private static IReadOnlyList<AsrLanguageOption> BuildUniqueLanguages()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<AsrLanguageOption>();
        foreach (var pack in Packs)
        {
            foreach (var lang in pack.Languages)
            {
                if (seen.Add(lang.Code))
                    list.Add(lang);
            }
        }
        return list;
    }

    public static string NormalizeLangCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return "fa";
        string c = code.Trim().ToLowerInvariant();
        if (AllUniqueLanguages.Any(l => l.Code == c))
            return c;
        return "fa";
    }

    public static AsrLanguageOption? FindLanguage(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        string c = code.Trim().ToLowerInvariant();
        return AllUniqueLanguages.FirstOrDefault(l => l.Code == c);
    }

    public static string DisplayNameForLang(string? code) =>
        FindLanguage(code)?.NativeName ?? (code?.Trim().ToUpperInvariant() ?? "FA");

    public static bool IsRtlLanguage(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return false;
        string c = code.Trim().ToLowerInvariant();
        return c is "fa" or "ar" or "ur";
    }

    public static IEnumerable<string> GetModelSearchDirectories()
    {
        yield return _userModelsDir;
        string baseDir = AppContext.BaseDirectory;
        yield return Path.Combine(baseDir, "Native", "Models");
        yield return Path.Combine(baseDir, "Models");
        yield return Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "Native", "Models"));
    }

    public static string? FindModelFileByName(string fileName)
    {
        foreach (string dir in GetModelSearchDirectories())
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            string cand = Path.Combine(dir, fileName);
            if (File.Exists(cand)) return cand;
        }
        return null;
    }

    /// <summary>
    /// Resolves the best installed .tzf model file for any language code (supports standalone fa.tzf/en.tzf as well as multi-lang packs like en-fa.tzf or fr-de.tzf).
    /// </summary>
    public static string? ResolveModelForLanguage(string langCode)
    {
        string c = NormalizeLangCode(langCode);

        // 1. Check direct single-language filename first (e.g. fa.tzf, en.tzf, ar.tzf, zh.tzf)
        string? direct = FindModelFileByName($"{c}.tzf");
        if (direct is not null) return direct;

        // 2. Check all catalog packs that include this language (e.g. en-fa.tzf, fr-de.tzf, en-es-it-pt.tzf)
        foreach (var pack in Packs)
        {
            if (pack.Languages.Any(l => l.Code == c))
            {
                string? found = FindModelFileByName(pack.FileNameUncompressed);
                if (found is not null) return found;
            }
        }

        return null;
    }

    public static bool IsPackInstalled(AsrModelPackSpec pack, out string? installedPath, out bool isUserDeletable)
    {
        // Check exact pack file in user Memory\Models first
        string userFile = Path.Combine(_userModelsDir, pack.FileNameUncompressed);
        if (File.Exists(userFile))
        {
            installedPath = userFile;
            isUserDeletable = true;
            return true;
        }

        // Check pack file in app Native\Models
        string? appPack = FindModelFileByName(pack.FileNameUncompressed);
        if (appPack is not null)
        {
            installedPath = appPack;
            isUserDeletable = false;
            return true;
        }

        // Special case: if user already has both fa.tzf and en.tzf locally, en-fa pack is effectively installed
        if (pack.Id == "en-fa")
        {
            string? faFile = FindModelFileByName("fa.tzf");
            string? enFile = FindModelFileByName("en.tzf");
            if (faFile is not null && enFile is not null)
            {
                installedPath = faFile;
                isUserDeletable = false;
                return true;
            }
        }

        installedPath = null;
        isUserDeletable = false;
        return false;
    }

    public static IReadOnlyList<AsrLanguageOption> GetInstalledLanguages()
    {
        var result = new List<AsrLanguageOption>();
        foreach (var lang in AllUniqueLanguages)
        {
            if (ResolveModelForLanguage(lang.Code) is not null)
                result.Add(lang);
        }
        return result;
    }

    public static async Task DownloadAndInstallPackAsync(
        AsrModelPackSpec pack,
        IProgress<(double Percent, string Stage)>? progress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(_userModelsDir);
        string destTzf = Path.Combine(_userModelsDir, pack.FileNameUncompressed);
        string tmpGz   = Path.Combine(_userModelsDir, $"{pack.Id}_{Guid.NewGuid():N}.tzf.gz.part");
        string tmpTzf  = Path.Combine(_userModelsDir, $"{pack.Id}_{Guid.NewGuid():N}.tzf.tmp");

        try
        {
            progress?.Report((1.0, $"Connecting to download {pack.Title}..."));
            using var req = new HttpRequestMessage(HttpMethod.Get, pack.DownloadUrl);
            req.Headers.UserAgent.ParseAdd("BRPLAYER/1.1");

            using var resp = await SharedHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            long totalBytes = resp.Content.Headers.ContentLength ?? (long)(pack.SizeMb * 1024.0 * 1024.0);
            await using (var netStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var gzOut = new FileStream(tmpGz, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] buffer = new byte[81920];
                long readTotal = 0;
                int n;
                var lastReport = DateTime.MinValue;

                while ((n = await netStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await gzOut.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                    readTotal += n;

                    if ((DateTime.UtcNow - lastReport).TotalMilliseconds >= 120)
                    {
                        double pct = totalBytes > 0 ? Math.Clamp((double)readTotal / totalBytes * 88.0, 2.0, 88.0) : 45.0;
                        double mb = readTotal / (1024.0 * 1024.0);
                        progress?.Report((pct, $"Downloading {mb:0.1} / {pack.SizeMb:0.1} MB..."));
                        lastReport = DateTime.UtcNow;
                    }
                }
            }

            progress?.Report((92.0, "Decompressing offline model..."));
            await DecompressAndValidateTzfAsync(tmpGz, tmpTzf, ct).ConfigureAwait(false);

            File.Move(tmpTzf, destTzf, overwrite: true);
            progress?.Report((100.0, "Installed"));
        }
        finally
        {
            try { if (File.Exists(tmpGz)) File.Delete(tmpGz); } catch { }
            try { if (File.Exists(tmpTzf)) File.Delete(tmpTzf); } catch { }
        }
    }

    public static async Task<string> ImportLocalModelAsync(string sourcePath, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            throw new FileNotFoundException("Model file not found.", sourcePath);

        Directory.CreateDirectory(_userModelsDir);
        string name = Path.GetFileName(sourcePath);

        if (name.EndsWith(".tzf.gz", StringComparison.OrdinalIgnoreCase))
        {
            string outName = name[..^3];
            string dest = Path.Combine(_userModelsDir, outName);
            string tmp = dest + ".tmp";
            try
            {
                await DecompressAndValidateTzfAsync(sourcePath, tmp, ct).ConfigureAwait(false);
                File.Move(tmp, dest, overwrite: true);
                return outName;
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        if (name.EndsWith(".tzf", StringComparison.OrdinalIgnoreCase))
        {
            ValidateTzfHeader(sourcePath);
            string dest = Path.Combine(_userModelsDir, name);
            string tmp = dest + ".tmp";
            try
            {
                File.Copy(sourcePath, tmp, overwrite: true);
                File.Move(tmp, dest, overwrite: true);
                return name;
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        throw new InvalidOperationException("Please select a .tzf or .tzf.gz tinyasr model file.");
    }

    public static bool DeleteUserPack(AsrModelPackSpec pack)
    {
        string userFile = Path.Combine(_userModelsDir, pack.FileNameUncompressed);
        if (!File.Exists(userFile)) return false;
        File.Delete(userFile);
        return true;
    }

    private static async Task DecompressAndValidateTzfAsync(string gzPath, string outPath, CancellationToken ct)
    {
        await using (var fsIn = new FileStream(gzPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
        await using (var gz = new GZipStream(fsIn, CompressionMode.Decompress))
        await using (var fsOut = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            await gz.CopyToAsync(fsOut, 81920, ct).ConfigureAwait(false);
        }
        ValidateTzfHeader(outPath);
    }

    private static void ValidateTzfHeader(string tzfPath)
    {
        var fi = new FileInfo(tzfPath);
        if (!fi.Exists || fi.Length < 1024 * 1024)
            throw new InvalidDataException("Model file is incomplete or too small.");

        byte[] magic = new byte[4];
        using (var fs = File.OpenRead(tzfPath))
        {
            if (fs.Read(magic, 0, 4) < 3 || magic[0] != (byte)'T' || magic[1] != (byte)'Z' || magic[2] != (byte)'F')
                throw new InvalidDataException("Invalid tinyasr model header (expected TZF).");
        }
    }
}
