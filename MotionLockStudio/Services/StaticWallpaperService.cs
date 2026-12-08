using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MotionLockStudio.Services;

/// <summary>
/// Applies static photo wallpapers using Smart Fill center-cropping and documented SystemParametersInfo.
/// </summary>
public static class StaticWallpaperService
{
    private const uint SPI_SETDESKWALLPAPER = 0x0014;
    private const uint SPI_GETDESKWALLPAPER = 0x0073;
    private const uint SPIF_UPDATEINIFILE = 0x0001;
    private const uint SPIF_SENDCHANGE = 0x0002;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, string? pvParam, uint fWinIni);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, System.Text.StringBuilder pvParam, uint fWinIni);

    public static string DesktopCacheFolder { get; } = Path.Combine(
        SettingsStore.SettingsFolder, "desktop");

    public static string PreparedDesktopPhotoPath { get; } = Path.Combine(
        DesktopCacheFolder, "MotionLock_Desktop.jpg");

    public static string PreviousWallpaperBackupFile { get; } = Path.Combine(
        DesktopCacheFolder, "previous_wallpaper_path.txt");

    public static string? GetCurrentWindowsWallpaperPath()
    {
        try
        {
            var sb = new System.Text.StringBuilder(520);
            if (SystemParametersInfo(SPI_GETDESKWALLPAPER, (uint)sb.Capacity, sb, 0))
            {
                var path = sb.ToString().TrimEnd('\0').Trim();
                return string.IsNullOrWhiteSpace(path) ? null : path;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("StaticWallpaper", $"Could not query current Windows wallpaper: {ex.Message}");
        }
        return null;
    }

    public static void BackupCurrentWallpaperIfNeeded()
    {
        try
        {
            var current = GetCurrentWindowsWallpaperPath();
            if (string.IsNullOrWhiteSpace(current)) return;
            if (string.Equals(Path.GetFullPath(current), Path.GetFullPath(PreparedDesktopPhotoPath), StringComparison.OrdinalIgnoreCase))
                return;

            Directory.CreateDirectory(DesktopCacheFolder);
            File.WriteAllText(PreviousWallpaperBackupFile, current);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("StaticWallpaper", $"Could not back up previous wallpaper path: {ex.Message}");
        }
    }

    public static bool RestorePreviousWallpaper(out string message)
    {
        try
        {
            string? target = null;
            if (File.Exists(PreviousWallpaperBackupFile))
            {
                var saved = File.ReadAllText(PreviousWallpaperBackupFile).Trim();
                if (!string.IsNullOrWhiteSpace(saved) && File.Exists(saved))
                    target = saved;
            }

            target ??= GetCurrentWindowsWallpaperPath();
            if (!string.IsNullOrWhiteSpace(target) && File.Exists(target))
            {
                if (SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, target, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE))
                {
                    message = $"Restored Windows wallpaper ({Path.GetFileName(target)}).";
                    AppLogger.Info("StaticWallpaper", message);
                    return true;
                }
            }

            // Even if no image file path is available, broadcast a desktop refresh.
            SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, (string?)null, SPIF_SENDCHANGE);
            message = "Desktop wallpaper refresh broadcast sent to Windows Explorer.";
            return true;
        }
        catch (Exception ex)
        {
            message = $"Failed to restore previous wallpaper: {ex.Message}";
            AppLogger.Warn("StaticWallpaper", message);
            return false;
        }
    }

    public static bool ApplyPhotoWallpaper(string sourcePhotoPath, VideoScalingMode scalingMode, out string message)
    {
        if (string.IsNullOrWhiteSpace(sourcePhotoPath) || !File.Exists(sourcePhotoPath))
        {
            message = "Selected photo file could not be found.";
            return false;
        }

        try
        {
            BackupCurrentWallpaperIfNeeded();
            int targetW = Math.Max(640, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN));
            int targetH = Math.Max(480, NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN));

            PreparePhotoForDisplay(sourcePhotoPath, PreparedDesktopPhotoPath, targetW, targetH, scalingMode);

            if (!SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, PreparedDesktopPhotoPath, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE))
            {
                int err = Marshal.GetLastWin32Error();
                message = $"Windows failed to set desktop wallpaper (Win32 error {err}).";
                AppLogger.Warn("StaticWallpaper", message);
                return false;
            }

            AppLogger.Info("StaticWallpaper", $"Applied static desktop wallpaper ({targetW}x{targetH}, {scalingMode}): '{Path.GetFileName(sourcePhotoPath)}'.");
            message = $"Desktop wallpaper updated ({Path.GetFileName(sourcePhotoPath)}).";
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error("StaticWallpaper", "Failed to apply static photo wallpaper.", ex);
            message = $"Unable to apply photo wallpaper: {ex.Message}";
            return false;
        }
    }

    public static void PreparePhotoForDisplay(
        string sourcePhotoPath,
        string outputJpgPath,
        int targetWidth,
        int targetHeight,
        VideoScalingMode scalingMode)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.UriSource = new Uri(Path.GetFullPath(sourcePhotoPath), UriKind.Absolute);
        bmp.EndInit();
        bmp.Freeze();

        BitmapSource processed = bmp;
        if (scalingMode == VideoScalingMode.SmartFill)
        {
            var layout = VideoScalingService.CalculateLayout(
                bmp.PixelWidth, bmp.PixelHeight, targetWidth, targetHeight, VideoScalingMode.SmartFill);

            if (layout.CropWidth > 0 && layout.CropHeight > 0 &&
                (layout.CropWidth != bmp.PixelWidth || layout.CropHeight != bmp.PixelHeight))
            {
                processed = new CroppedBitmap(
                    bmp,
                    new Int32Rect(layout.CropLeft, layout.CropTop, layout.CropWidth, layout.CropHeight));
            }
        }

        var converted = new FormatConvertedBitmap(processed, PixelFormats.Bgr32, null, 0);
        var dir = Path.GetDirectoryName(outputJpgPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var temp = outputJpgPath + $".{Guid.NewGuid():N}.tmp";
        var encoder = new JpegBitmapEncoder { QualityLevel = 95 };
        encoder.Frames.Add(BitmapFrame.Create(converted));
        using (var fs = File.Create(temp))
            encoder.Save(fs);
        File.Move(temp, outputJpgPath, overwrite: true);
    }
}
