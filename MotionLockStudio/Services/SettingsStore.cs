using System.IO;
using System.Text.Json;
using MotionLockStudio.Models;

namespace MotionLockStudio.Services;

/// <summary>
/// Persists user settings as JSON under %LOCALAPPDATA%\MotionLockStudio\settings.json
/// with path validation, corruption recovery, and atomic writes.
/// </summary>
public static class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static string SettingsFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MotionLockStudio");

    public static string SettingsFilePath { get; } = Path.Combine(SettingsFolder, "settings.json");

    public static AppSettings Load()
    {
        return LoadFrom(SettingsFilePath);
    }

    public static AppSettings LoadFrom(string filePath)
    {
        try
        {
            if (!File.Exists(filePath))
                return new AppSettings();

            var json = File.ReadAllText(filePath);
            var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            if (loaded is null)
                return new AppSettings();

            Normalize(loaded);
            return loaded;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Settings", $"Corrupted or unreadable settings at '{filePath}'; falling back to defaults. {ex.Message}");
            TryBackupCorrupted(filePath);
            return new AppSettings();
        }
    }

    public static void Save(AppSettings settings)
    {
        SaveTo(settings, SettingsFilePath);
    }

    public static void SaveTo(AppSettings settings, string filePath)
    {
        Normalize(settings);
        var directory = Path.GetDirectoryName(filePath)
            ?? throw new InvalidOperationException("Settings path has no directory.");
        Directory.CreateDirectory(directory);

        var tempPath = Path.Combine(directory, $"{Path.GetFileName(filePath)}.{Guid.NewGuid():N}.tmp");
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, filePath, overwrite: true);
    }

    public static AppSettings Reset()
    {
        var defaults = new AppSettings();
        Save(defaults);
        AppLogger.Info("Settings", "Settings reset to safe defaults.");
        return defaults;
    }

    public static void AddRecentVideo(AppSettings settings, string videoPath)
    {
        if (string.IsNullOrWhiteSpace(videoPath)) return;
        var fullPath = Path.GetFullPath(videoPath);
        settings.VideoPath = fullPath;

        settings.RecentVideos.RemoveAll(p => string.Equals(p, fullPath, StringComparison.OrdinalIgnoreCase));
        settings.RecentVideos.Insert(0, fullPath);
        if (settings.RecentVideos.Count > 8)
            settings.RecentVideos.RemoveRange(8, settings.RecentVideos.Count - 8);
    }

    private static void Normalize(AppSettings settings)
    {
        settings.RecentVideos ??= new List<string>();
        settings.RecentVideos = settings.RecentVideos
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();

        if (!string.IsNullOrWhiteSpace(settings.VideoPath))
        {
            try
            {
                settings.VideoPath = Path.GetFullPath(settings.VideoPath);
            }
            catch
            {
                settings.VideoPath = null;
            }
        }

        if (settings.VideoStretchMode == "UniformToFill")
            settings.VideoStretchMode = "SmartFill";

        if (settings.VideoStretchMode is not ("SmartFill" or "Uniform"))
            settings.VideoStretchMode = "SmartFill";

        if (settings.ThemeMode is not ("Dark" or "Light" or "System"))
            settings.ThemeMode = "Dark";

        if (settings.RotationOrder is not ("Sequential" or "Shuffle"))
            settings.RotationOrder = "Sequential";

        if (settings.RotationIntervalMinutes < 1)
            settings.RotationIntervalMinutes = 15;

        settings.RotationPlaylistIds ??= new List<string>();
    }

    private static void TryBackupCorrupted(string filePath)
    {
        try
        {
            if (!File.Exists(filePath)) return;
            var corruptPath = filePath + $".corrupt.{DateTime.Now:yyyyMMddHHmmss}";
            File.Copy(filePath, corruptPath, overwrite: true);
        }
        catch
        {
            // Ignore backup errors.
        }
    }
}
