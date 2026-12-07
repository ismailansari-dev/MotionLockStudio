using System.IO;

namespace MotionLockStudio.Services;

public sealed record VideoValidationResult(
    bool IsValid,
    string? NormalizedPath,
    string FileName,
    long FileSizeBytes,
    string FormattedSize,
    string Extension,
    string ErrorMessage);

public static class VideoValidationService
{
    private static readonly HashSet<string> KnownExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".mov", ".wmv", ".avi", ".mpg", ".mpeg", ".mkv", ".webm"
    };

    public static VideoValidationResult Validate(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new VideoValidationResult(false, null, "None", 0, "0 B", string.Empty,
                "No video file is selected.");
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path.Trim());
        }
        catch (Exception ex)
        {
            return new VideoValidationResult(false, null, path, 0, "0 B", string.Empty,
                $"Invalid file path: {ex.Message}");
        }

        var fileName = Path.GetFileName(fullPath);
        var ext = Path.GetExtension(fullPath);

        if (!File.Exists(fullPath))
        {
            return new VideoValidationResult(false, fullPath, fileName, 0, "0 B", ext,
                "The selected video file could not be found on disk.");
        }

        try
        {
            var info = new FileInfo(fullPath);
            if (info.Length <= 0)
            {
                return new VideoValidationResult(false, fullPath, fileName, 0, "0 B", ext,
                    "The selected video file is empty (0 bytes).");
            }

            // Verify read access before handing off to MediaElement.
            using (File.Open(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) { }

            var warning = KnownExtensions.Contains(ext)
                ? string.Empty
                : $"Uncommon video extension '{ext}'. Playback depends on installed Windows Media Foundation codecs.";

            return new VideoValidationResult(
                true,
                fullPath,
                fileName,
                info.Length,
                FormatBytes(info.Length),
                ext.ToUpperInvariant().TrimStart('.'),
                warning);
        }
        catch (UnauthorizedAccessException)
        {
            return new VideoValidationResult(false, fullPath, fileName, 0, "0 B", ext,
                "Permission denied reading the selected video file.");
        }
        catch (IOException ex)
        {
            return new VideoValidationResult(false, fullPath, fileName, 0, "0 B", ext,
                $"Cannot access the video file: {ex.Message}");
        }
    }

    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return $"{value:0.#} {units[unit]}";
    }
}
