using System.IO;

namespace MotionLockStudio.Models;

public enum MediaKind
{
    Photo,
    Video
}

public sealed class MediaLibraryItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string FilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public MediaKind MediaType { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string Resolution { get; set; } = "Unknown";
    public string FileSizeText { get; set; } = string.Empty;
    public string? ThumbnailPath { get; set; }
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;

    public bool IsAvailable => !string.IsNullOrWhiteSpace(FilePath) && File.Exists(FilePath);
    public string MediaTypeLabel => MediaType == MediaKind.Photo ? "PHOTO" : "VIDEO";
}
