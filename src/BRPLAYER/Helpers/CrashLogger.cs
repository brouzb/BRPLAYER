namespace BRPLAYER.Helpers;

/// <summary>
/// Lightweight offline file logger so startup or runtime exceptions are never silent.
/// </summary>
public static class CrashLogger
{
    private static readonly object Sync = new();

    public static string LogFilePath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BRPLAYER", "logs", "brplayer.log");

    public static void LogInfo(string message) => WriteLine("INFO", message);

    public static void LogError(string context, Exception ex) =>
        WriteLine("ERROR", $"{context}: {ex}");

    public static void LogWarning(string context, string message) =>
        WriteLine("WARN", $"{context}: {message}");

    private static void WriteLine(string level, string text)
    {
        try
        {
            lock (Sync)
            {
                string? dir = Path.GetDirectoryName(LogFilePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                if (File.Exists(LogFilePath) && new FileInfo(LogFilePath).Length > 2 * 1024 * 1024)
                {
                    string prev = LogFilePath + ".old";
                    File.Move(LogFilePath, prev, overwrite: true);
                }

                string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {text}{Environment.NewLine}";
                File.AppendAllText(LogFilePath, line);
            }
        }
        catch { }
    }
}
