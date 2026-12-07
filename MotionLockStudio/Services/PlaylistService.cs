using System.IO;
using System.Text.Json;
using MotionLockStudio.Models;

namespace MotionLockStudio.Services;

/// <summary>
/// Persists named wallpaper playlists under %LOCALAPPDATA%\MotionLockStudio\playlists.json
/// with atomic writes and safe item reordering.
/// </summary>
public static class PlaylistService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string PlaylistsFilePath { get; } = Path.Combine(SettingsStore.SettingsFolder, "playlists.json");

    public static List<WallpaperPlaylist> Load(AppSettings? migrateFrom = null) =>
        LoadFrom(PlaylistsFilePath, migrateFrom);

    public static List<WallpaperPlaylist> LoadFrom(string filePath, AppSettings? migrateFrom = null)
    {
        List<WallpaperPlaylist> playlists;
        try
        {
            if (File.Exists(filePath))
            {
                var json = File.ReadAllText(filePath);
                playlists = JsonSerializer.Deserialize<List<WallpaperPlaylist>>(json, JsonOptions) ?? new();
                foreach (var pl in playlists)
                {
                    pl.ItemIds = pl.ItemIds?
                        .Where(id => !string.IsNullOrWhiteSpace(id))
                        .Distinct(StringComparer.Ordinal)
                        .ToList() ?? new List<string>();
                    pl.Order = pl.Order == "Shuffle" ? "Shuffle" : "Sequential";
                    pl.IntervalMinutes = Math.Max(1, pl.IntervalMinutes);
                }
            }
            else
            {
                playlists = new();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Playlist", $"Corrupted playlists file '{filePath}'; starting with default. {ex.Message}");
            playlists = new();
        }

        if (playlists.Count == 0)
        {
            var initial = new WallpaperPlaylist
            {
                Name = "Default Playlist",
                ItemIds = migrateFrom?.RotationPlaylistIds?.Distinct().ToList() ?? new List<string>(),
                Order = migrateFrom?.RotationOrder == "Shuffle" ? "Shuffle" : "Sequential",
                IntervalMinutes = Math.Max(1, migrateFrom?.RotationIntervalMinutes ?? 15)
            };
            playlists.Add(initial);
            SaveTo(playlists, filePath);
        }

        return playlists;
    }

    public static void Save(IReadOnlyList<WallpaperPlaylist> playlists) => SaveTo(playlists, PlaylistsFilePath);

    public static void SaveTo(IReadOnlyList<WallpaperPlaylist> playlists, string filePath)
    {
        var dir = Path.GetDirectoryName(filePath)
            ?? throw new InvalidOperationException("Playlists path has no directory.");
        Directory.CreateDirectory(dir);

        var temp = Path.Combine(dir, $"{Path.GetFileName(filePath)}.{Guid.NewGuid():N}.tmp");
        File.WriteAllText(temp, JsonSerializer.Serialize(playlists, JsonOptions));
        File.Move(temp, filePath, overwrite: true);
    }

    public static WallpaperPlaylist CreatePlaylist(List<WallpaperPlaylist> playlists, string name)
    {
        var clean = string.IsNullOrWhiteSpace(name) ? $"Playlist {playlists.Count + 1}" : name.Trim();
        var pl = new WallpaperPlaylist { Name = clean };
        playlists.Add(pl);
        return pl;
    }

    public static bool RenamePlaylist(WallpaperPlaylist playlist, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName)) return false;
        playlist.Name = newName.Trim();
        playlist.UpdatedUtc = DateTime.UtcNow;
        return true;
    }

    public static void AddItem(WallpaperPlaylist playlist, string itemId)
    {
        if (string.IsNullOrWhiteSpace(itemId)) return;
        if (!playlist.ItemIds.Contains(itemId, StringComparer.Ordinal))
        {
            playlist.ItemIds.Add(itemId);
            playlist.UpdatedUtc = DateTime.UtcNow;
        }
    }

    public static bool RemoveItem(WallpaperPlaylist playlist, string itemId)
    {
        bool removed = playlist.ItemIds.Remove(itemId);
        if (removed)
            playlist.UpdatedUtc = DateTime.UtcNow;
        return removed;
    }

    public static bool ReorderItem(WallpaperPlaylist playlist, int oldIndex, int newIndex)
    {
        if (oldIndex < 0 || oldIndex >= playlist.ItemIds.Count ||
            newIndex < 0 || newIndex >= playlist.ItemIds.Count ||
            oldIndex == newIndex)
        {
            return false;
        }

        var item = playlist.ItemIds[oldIndex];
        playlist.ItemIds.RemoveAt(oldIndex);
        playlist.ItemIds.Insert(newIndex, item);
        playlist.UpdatedUtc = DateTime.UtcNow;
        return true;
    }

    public static List<MediaLibraryItem> ResolveAvailableItems(
        WallpaperPlaylist playlist,
        IReadOnlyList<MediaLibraryItem> library)
    {
        var byId = library.ToDictionary(i => i.Id, StringComparer.Ordinal);
        var resolved = new List<MediaLibraryItem>();
        foreach (var id in playlist.ItemIds)
        {
            if (byId.TryGetValue(id, out var item) && item.IsAvailable)
                resolved.Add(item);
        }
        return resolved;
    }
}
