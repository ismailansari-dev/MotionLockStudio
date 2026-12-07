using System.IO;
using System.Windows;
using System.Windows.Threading;
using MotionLockStudio.Services;

namespace MotionLockStudio;

public partial class App : Application
{
    private SingleInstanceService? _singleInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Any(a => a.Equals("--disable-experimental-lock", StringComparison.OrdinalIgnoreCase)))
        {
            var cfg = SettingsStore.Load();
            ExperimentalLockScreenGateService.DisableAndRestoreNative(cfg);
            Shutdown(0);
            return;
        }

        if (e.Args.Any(a => a.Equals("--renderer-harness", StringComparison.OrdinalIgnoreCase)))
        {
            RegisterExceptionHandlers();
            var harness = new Views.RendererHarnessWindow();
            MainWindow = harness;
            harness.Show();
            return;
        }

        if (e.Args.Any(a => a.Equals("--software-render", StringComparison.OrdinalIgnoreCase)))
        {
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        }

        RegisterExceptionHandlers();
        base.OnStartup(e);

        var settings = SettingsStore.Load();
        ThemeService.ApplyTheme(settings.ThemeMode);

        var launch = ScreensaverArgsParser.Parse(e.Args);
        AppLogger.Info("Startup",
            $"MotionLock Studio v1.0.0 starting | OS={Environment.OSVersion.VersionString} | Arch={Environment.Is64BitProcess} | Mode={launch.Command}");

        // Screensaver modes (/s, /p) run independently and never activate/interfere with an existing Dashboard.
        if (launch.Command == ScreensaverCommand.StartFullScreen)
        {
            var mediaPath = !string.IsNullOrWhiteSpace(settings.ScreensaverMediaPath)
                ? settings.ScreensaverMediaPath
                : settings.VideoPath;

            if (string.IsNullOrWhiteSpace(mediaPath) || !File.Exists(mediaPath))
            {
                AppLogger.Warn("Screensaver", "Cannot start /s screensaver: No valid media file is configured.");
                Shutdown();
                return;
            }

            var saver = new PlaybackWindow(mediaPath, PlaybackMode.ScreensaverFull, settings);
            MainWindow = saver;
            saver.Show();
            return;
        }

        if (launch.Command == ScreensaverCommand.Preview)
        {
            var mediaPath = !string.IsNullOrWhiteSpace(settings.ScreensaverMediaPath)
                ? settings.ScreensaverMediaPath
                : settings.VideoPath;

            if (string.IsNullOrWhiteSpace(mediaPath) || !File.Exists(mediaPath))
            {
                AppLogger.Warn("Screensaver", "Cannot start /p preview: No valid media file is configured.");
                Shutdown();
                return;
            }

            var mode = launch.PreviewHwnd != IntPtr.Zero
                ? PlaybackMode.ScreensaverMiniPreview
                : PlaybackMode.ScreensaverFull;

            var preview = new PlaybackWindow(
                mediaPath,
                mode,
                settings,
                previewParentHwnd: launch.PreviewHwnd);
            MainWindow = preview;
            preview.Show();
            return;
        }

        // Normal & /c configuration modes enforce single-instance dashboard behavior.
        _singleInstance = new SingleInstanceService();
        if (!_singleInstance.TryAcquirePrimary(() => Dispatcher.BeginInvoke(ActivateExistingMainWindow)))
        {
            AppLogger.Info("SingleInstance", "Second normal launch detected; activating existing MotionLock Studio window.");
            SingleInstanceService.SignalExistingInstance();
            _singleInstance.Dispose();
            _singleInstance = null;
            Shutdown();
            return;
        }

        var initialTab = launch.Command == ScreensaverCommand.Configure ? "Screensaver" : "Home";
        var main = new MainWindow(initialTab);
        MainWindow = main;
        main.Show();
        main.Activate();
    }

    private void ActivateExistingMainWindow()
    {
        if (MainWindow is null) return;
        if (!MainWindow.IsVisible)
            MainWindow.Show();
        if (MainWindow.WindowState == WindowState.Minimized)
            MainWindow.WindowState = WindowState.Normal;
        MainWindow.Activate();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstance?.Dispose();
        _singleInstance = null;
        VlcEngineService.Shutdown();
        base.OnExit(e);
    }

    private void RegisterExceptionHandlers()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLogger.Error("UnhandledUI", "Unhandled UI thread exception.", e.Exception);
        MessageBox.Show(
            $"An unexpected error occurred:\n\n{e.Exception.Message}\n\nDetails were written to:\n{AppLogger.LogFilePath}",
            "MotionLock Studio — Error",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            AppLogger.Error("UnhandledDomain", "Fatal domain exception.", ex);
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        AppLogger.Error("UnhandledTask", "Unobserved task exception.", e.Exception);
        e.SetObserved();
    }
}
