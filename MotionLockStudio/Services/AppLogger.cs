using System.IO;
using System.Text;

namespace MotionLockStudio.Services;

/// <summary>
/// Thread-safe local diagnostic logger writing to %LOCALAPPDATA%\MotionLockStudio\logs\app.log.
/// Never logs credentials or sensitive user data.
/// </summary>
public static class AppLogger
{
    private static readonly object SyncLock = new();
    private const long MaxLogBytes = 2 * 1024 * 1024; // 2 MB cap

    public static string LogDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MotionLockStudio",
        "logs");

    public static string LogFilePath { get; } = Path.Combine(LogDirectory, "app.log");

    public static void Info(string category, string message) => Write("INFO", category, message);

    public static void Warn(string category, string message) => Write("WARN", category, message);

    public static void Error(string category, string message, Exception? ex = null)
    {
        var full = ex is null ? message : $"{message} | {ex.GetType().Name}: {ex.Message}";
        Write("ERROR", category, full);
    }

    public static string ReadRecentLines(int maxLines = 80)
    {
        lock (SyncLock)
        {
            try
            {
                if (!File.Exists(LogFilePath))
                    return "No diagnostic log entries yet.";

                var lines = File.ReadAllLines(LogFilePath, Encoding.UTF8);
                if (lines.Length <= maxLines)
                    return string.Join(Environment.NewLine, lines);

                return string.Join(Environment.NewLine, lines.Skip(lines.Length - maxLines));
            }
            catch (Exception ex)
            {
                return $"Unable to read log file: {ex.Message}";
            }
        }
    }

    public static IReadOnlyList<string> GetRecentErrorMessages(int maxCount = 10)
    {
        lock (SyncLock)
        {
            try
            {
                if (!File.Exists(LogFilePath))
                    return Array.Empty<string>();

                return File.ReadAllLines(LogFilePath, Encoding.UTF8)
                    .Where(l => l.Contains("[ERROR]", StringComparison.Ordinal))
                    .TakeLast(Math.Max(1, maxCount))
                    .Select(RedactPersonalPaths)
                    .ToList();
            }
            catch
            {
                return Array.Empty<string>();
            }
        }
    }

    public static string RedactPersonalPaths(string input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        return System.Text.RegularExpressions.Regex.Replace(
            input,
            @"[A-Za-z]:\\Users\\[^\\""'\s]+",
            @"<USER_PROFILE>",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    private static void Write(string level, string category, string message)
    {
        lock (SyncLock)
        {
            try
            {
                Directory.CreateDirectory(LogDirectory);
                RotateIfNeeded();
                var timestamp = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
                var line = $"[{timestamp}] [{level}] [{category}] {Sanitize(message)}{Environment.NewLine}";
                File.AppendAllText(LogFilePath, line, Encoding.UTF8);
            }
            catch
            {
                // Logging must never crash the application.
            }
        }
    }

    private static void RotateIfNeeded()
    {
        if (!File.Exists(LogFilePath)) return;
        var info = new FileInfo(LogFilePath);
        if (info.Length < MaxLogBytes) return;

        var backupPath = LogFilePath + ".prev";
        if (File.Exists(backupPath))
            File.Delete(backupPath);
        File.Move(LogFilePath, backupPath);
    }

    private static string Sanitize(string input) =>
        input.Replace('\r', ' ').Replace('\n', ' ').Trim();
}
