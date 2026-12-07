namespace MotionLockStudio.Models;

public sealed class WallpaperPlaylist
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Default Playlist";
    public List<string> ItemIds { get; set; } = new();
    public string Order { get; set; } = "Sequential"; // Sequential, Shuffle
    public int IntervalMinutes { get; set; } = 15;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class MonitorWallpaperConfig
{
    public string DeviceName { get; set; } = string.Empty;
    public string? MediaPath { get; set; }
    public string StretchMode { get; set; } = "SmartFill";
}
