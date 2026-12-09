using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MotionLockStudio.Models;

namespace MotionLockStudio.Services;

public enum MediaFilter
{
    All,
    Photos,
    Videos
}

public enum MediaSortOrder
{
    Newest,
    Name,
    Type
}

public sealed record MediaImportResult(
    List<MediaLibraryItem> Added,
    int SkippedDuplicates,
    int SkippedUnsupportedOrMissing);

public sealed record MediaLibraryRefreshResult(
    int TotalCount,
    int AvailableCount,
    int MissingCount,
    int ThumbnailsRegenerated);

/// <summary>
/// Manages the central media library metadata under %LOCALAPPDATA%\MotionLockStudio\library.json
/// without duplicating user source files.
/// </summary>
public static class MediaLibraryService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static readonly HashSet<string> PhotoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".webp", ".tif", ".tiff"
    };

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".mov", ".wmv", ".avi", ".mpg", ".mpeg", ".mkv", ".webm"
    };

    public static string LibraryFolder => SettingsStore.SettingsFolder;
    public static string LibraryFilePath { get; } = Path.Combine(LibraryFolder, "library.json");
    public static string ThumbnailsFolder { get; } = Path.Combine(LibraryFolder, "thumbnails");

    public static bool IsPhotoFile(string path) => PhotoExtensions.Contains(Path.GetExtension(path));
    public static bool IsVideoFile(string path) => VideoExtensions.Contains(Path.GetExtension(path));
    public static bool IsSupportedMedia(string path) => IsPhotoFile(path) || IsVideoFile(path);

    public static List<MediaLibraryItem> Load(AppSettings? migrateFrom = null) =>
        LoadFrom(LibraryFilePath, migrateFrom);

    public static List<MediaLibraryItem> LoadFrom(string filePath, AppSettings? migrateFrom = null)
    {
        List<MediaLibraryItem> items;
        try
        {
            if (File.Exists(filePath))
            {
                var json = File.ReadAllText(filePath);
                items = JsonSerializer.Deserialize<List<MediaLibraryItem>>(json, JsonOptions) ?? new();
            }
            else
            {
                items = new();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Library", $"Corrupted library file '{filePath}'; starting empty. {ex.Message}");
            items = new();
        }

        if (migrateFrom is not null)
        {
            bool changed = false;
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(migrateFrom.VideoPath))
                candidates.Add(migrateFrom.VideoPath);
            if (migrateFrom.RecentVideos is not null)
                candidates.AddRange(migrateFrom.RecentVideos);

            foreach (var path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (File.Exists(path) &&
                    IsSupportedMedia(path) &&
                    !items.Any(i => string.Equals(i.FilePath, path, StringComparison.OrdinalIgnoreCase)))
                {
                    items.Add(CreateItemMetadataOnly(path));
                    changed = true;
                }
            }

            if (changed)
                SaveTo(items, filePath);
        }

        return items;
    }

    public static void Save(IReadOnlyList<MediaLibraryItem> items) => SaveTo(items, LibraryFilePath);

    public static void SaveTo(IReadOnlyList<MediaLibraryItem> items, string filePath)
    {
        var dir = Path.GetDirectoryName(filePath)
            ?? throw new InvalidOperationException("Library path has no directory.");
        Directory.CreateDirectory(dir);

        var temp = Path.Combine(dir, $"{Path.GetFileName(filePath)}.{Guid.NewGuid():N}.tmp");
        File.WriteAllText(temp, JsonSerializer.Serialize(items, JsonOptions));
        File.Move(temp, filePath, overwrite: true);
    }

    public static IReadOnlyList<MediaLibraryItem> Query(
        IEnumerable<MediaLibraryItem> items,
        string? searchQuery,
        MediaFilter filter) =>
        Query(items, searchQuery, filter, MediaSortOrder.Newest);

    public static IReadOnlyList<MediaLibraryItem> Query(
        IEnumerable<MediaLibraryItem> items,
        string? searchQuery,
        MediaFilter filter,
        MediaSortOrder sortOrder)
    {
        var filtered = items.Where(i => filter switch
        {
            MediaFilter.Photos => i.MediaType == MediaKind.Photo,
            MediaFilter.Videos => i.MediaType == MediaKind.Video,
            _ => true
        });

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            var q = searchQuery.Trim();
            filtered = filtered.Where(i =>
                i.FileName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                i.Resolution.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        return sortOrder switch
        {
            MediaSortOrder.Name => filtered.OrderBy(i => i.FileName, StringComparer.OrdinalIgnoreCase).ToList(),
            MediaSortOrder.Type => filtered.OrderBy(i => i.MediaType).ThenBy(i => i.FileName, StringComparer.OrdinalIgnoreCase).ToList(),
            _ => filtered.OrderByDescending(i => i.AddedUtc).ToList()
        };
    }

    public static IReadOnlyList<string> EnumerateSupportedMediaInFolder(string folderPath, bool recursive = true)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return Array.Empty<string>();

        var results = new List<string>();
        var pending = new Stack<string>();
        pending.Push(Path.GetFullPath(folderPath));

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            try
            {
                foreach (var file in Directory.EnumerateFiles(current))
                {
                    if (IsSupportedMedia(file))
                        results.Add(file);
                }

                if (recursive)
                {
                    foreach (var subDir in Directory.EnumerateDirectories(current))
                        pending.Push(subDir);
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                AppLogger.Warn("Library", $"Skipped inaccessible folder '{AppLogger.RedactPersonalPaths(current)}': {ex.Message}");
            }
        }

        return results;
    }

    public static MediaLibraryItem CreateItemMetadataOnly(string filePath)
    {
        var fullPath = Path.GetFullPath(filePath);
        var kind = IsPhotoFile(fullPath) ? MediaKind.Photo : MediaKind.Video;
        long size = File.Exists(fullPath) ? new FileInfo(fullPath).Length : 0;

        int w = 0, h = 0;
        if (kind == MediaKind.Photo && File.Exists(fullPath))
        {
            try
            {
                using var fs = File.OpenRead(fullPath);
                var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                if (decoder.Frames.Count > 0)
                {
                    w = decoder.Frames[0].PixelWidth;
                    h = decoder.Frames[0].PixelHeight;
                }
            }
            catch { }
        }

        return new MediaLibraryItem
        {
            FilePath = fullPath,
            FileName = Path.GetFileName(fullPath),
            MediaType = kind,
            Width = w,
            Height = h,
            Resolution = w > 0 && h > 0 ? $"{w} × {h}" : "Pending",
            FileSizeText = VideoValidationService.FormatBytes(size),
            AddedUtc = DateTime.UtcNow
        };
    }

    public static async Task<List<MediaLibraryItem>> ImportFilesAsync(
        List<MediaLibraryItem> library,
        IEnumerable<string> filePaths,
        CancellationToken ct = default)
    {
        var result = await ImportFilesDetailedAsync(library, filePaths, ct);
        return result.Added;
    }

    public static async Task<MediaImportResult> ImportFilesDetailedAsync(
        List<MediaLibraryItem> library,
        IEnumerable<string> filePaths,
        CancellationToken ct = default)
    {
        var added = new List<MediaLibraryItem>();
        int duplicates = 0;
        int unsupported = 0;
        Directory.CreateDirectory(ThumbnailsFolder);

        foreach (var rawPath in filePaths)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(rawPath) || !File.Exists(rawPath) || !IsSupportedMedia(rawPath))
            {
                unsupported++;
                continue;
            }

            var fullPath = Path.GetFullPath(rawPath);
            if (library.Any(i => string.Equals(i.FilePath, fullPath, StringComparison.OrdinalIgnoreCase)))
            {
                duplicates++;
                continue;
            }

            var item = await Task.Run(() => CreateItemMetadataOnly(fullPath), ct);
            await EnsureThumbnailAsync(item, ct);

            library.Insert(0, item);
            added.Add(item);
        }

        if (added.Count > 0)
            Save(library);

        return new MediaImportResult(added, duplicates, unsupported);
    }

    public static async Task<MediaLibraryRefreshResult> RefreshLibraryAsync(
        List<MediaLibraryItem> library,
        bool removeMissing = false,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(ThumbnailsFolder);
        int regenerated = 0;
        int missing = 0;
        bool changed = false;

        if (removeMissing)
        {
            int removed = library.RemoveAll(i => !i.IsAvailable);
            if (removed > 0)
                changed = true;
        }

        foreach (var item in library)
        {
            ct.ThrowIfCancellationRequested();
            if (!item.IsAvailable)
            {
                missing++;
                continue;
            }

            if (string.IsNullOrWhiteSpace(item.ThumbnailPath) || !File.Exists(item.ThumbnailPath))
            {
                await EnsureThumbnailAsync(item, ct);
                if (!string.IsNullOrWhiteSpace(item.ThumbnailPath) && File.Exists(item.ThumbnailPath))
                {
                    regenerated++;
                    changed = true;
                }
            }
        }

        if (changed)
            Save(library);

        int available = library.Count(i => i.IsAvailable);
        return new MediaLibraryRefreshResult(library.Count, available, missing, regenerated);
    }

    private static async Task EnsureThumbnailAsync(MediaLibraryItem item, CancellationToken ct)
    {
        var thumbPath = Path.Combine(ThumbnailsFolder, $"{item.Id}.jpg");
        try
        {
            if (item.MediaType == MediaKind.Photo)
            {
                await Task.Run(() => CreatePhotoThumbnail(item.FilePath, thumbPath, 480, 270), ct);
                item.ThumbnailPath = thumbPath;
            }
            else
            {
                var frame = await LockScreenFrameService.ExtractFrameAsync(
                    item.FilePath, TimeSpan.FromSeconds(1.5), 480, 270, thumbPath, ct);
                item.ThumbnailPath = thumbPath;
                if (frame.Width > 0 && frame.Height > 0 && item.Width == 0)
                {
                    item.Width = frame.Width;
                    item.Height = frame.Height;
                    item.Resolution = $"{frame.Width} × {frame.Height}";
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Library", $"Thumbnail generation skipped for '{item.FileName}': {ex.Message}");
        }
    }

    public static bool DeleteItem(List<MediaLibraryItem> library, string itemId)
    {
        var item = library.FirstOrDefault(i => i.Id == itemId);
        if (item is null) return false;

        library.Remove(item);
        try
        {
            if (!string.IsNullOrWhiteSpace(item.ThumbnailPath) && File.Exists(item.ThumbnailPath))
                File.Delete(item.ThumbnailPath);
        }
        catch { }

        Save(library);
        return true;
    }

    private static void CreatePhotoThumbnail(string sourcePath, string destJpgPath, int maxWidth, int maxHeight)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.DecodePixelWidth = maxWidth;
        bmp.UriSource = new Uri(sourcePath, UriKind.Absolute);
        bmp.EndInit();
        bmp.Freeze();

        var encoder = new JpegBitmapEncoder { QualityLevel = 88 };
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(destJpgPath);
        encoder.Save(fs);
    }
}
