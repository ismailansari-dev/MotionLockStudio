namespace MotionLockStudio.Services;

public enum ScreensaverCommand
{
    Normal,
    StartFullScreen,
    Preview,
    Configure
}

public sealed record ScreensaverLaunchOptions(ScreensaverCommand Command, IntPtr PreviewHwnd);

public static class ScreensaverArgsParser
{
    public static ScreensaverLaunchOptions Parse(string[]? args)
    {
        if (args is null || args.Length == 0)
            return new ScreensaverLaunchOptions(ScreensaverCommand.Normal, IntPtr.Zero);

        for (int i = 0; i < args.Length; i++)
        {
            var raw = args[i]?.Trim();
            if (string.IsNullOrEmpty(raw)) continue;

            var normalized = raw.TrimStart('/', '-');
            var parts = normalized.Split(':', 2, StringSplitOptions.TrimEntries);
            var flag = parts[0].ToLowerInvariant();

            switch (flag)
            {
                case "s":
                    return new ScreensaverLaunchOptions(ScreensaverCommand.StartFullScreen, IntPtr.Zero);

                case "p":
                {
                    var hwnd = IntPtr.Zero;
                    if (parts.Length == 2 && long.TryParse(parts[1], out var inlineHandle))
                    {
                        hwnd = new IntPtr(inlineHandle);
                    }
                    else if (i + 1 < args.Length && long.TryParse(args[i + 1], out var nextHandle))
                    {
                        hwnd = new IntPtr(nextHandle);
                    }
                    return new ScreensaverLaunchOptions(ScreensaverCommand.Preview, hwnd);
                }

                case "c":
                    return new ScreensaverLaunchOptions(ScreensaverCommand.Configure, IntPtr.Zero);
            }
        }

        return new ScreensaverLaunchOptions(ScreensaverCommand.Normal, IntPtr.Zero);
    }
}
