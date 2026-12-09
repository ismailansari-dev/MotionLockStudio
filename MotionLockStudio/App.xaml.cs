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
        if (Environment.GetEnvironmentVariable("MOTIONLOCK_SKIP_APP_ONSTARTUP") == "1")
        {
            base.OnStartup(e);
            return;
        }

        if (e.Args.Any(a => a.Equals("--disable-experimental-lock", StringComparison.OrdinalIgnoreCase)))
        {
            var cfg = SettingsStore.Load();
            ExperimentalLockScreenGateService.DisableAndRestoreNative(cfg);
            Shutdown(0);
            return;
        }

        if (e.Args.Any(a => a.Equals("--stop-all", StringComparison.OrdinalIgnoreCase)))
        {
            SingleInstanceService.SignalExistingInstance("STOP_AND_EXIT");
            new WorkerWDesktopHostService().DetachAndRestore(IntPtr.Zero, IntPtr.Zero, DesktopHostMode.None);
            StaticWallpaperService.RestorePreviousWallpaper(out _);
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

        if (e.Args.Any(a => a.Equals("--benchmark", StringComparison.OrdinalIgnoreCase)))
        {
            RegisterExceptionHandlers();
            RunBenchmarkMode(e.Args);
            return;
        }

        if (e.Args.Any(a => a.Equals("--stability-test", StringComparison.OrdinalIgnoreCase)))
        {
            RegisterExceptionHandlers();
            RunStabilityTestMode(e.Args);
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
        var appVer = (System.Reflection.Assembly.GetExecutingAssembly()
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .FirstOrDefault() as System.Reflection.AssemblyInformationalVersionAttribute)?.InformationalVersion ?? "1.0.1";
        AppLogger.Info("Startup",
            $"MotionLock Studio v{appVer} starting | OS={Environment.OSVersion.VersionString} | Arch={Environment.Is64BitProcess} | Mode={launch.Command}");

        // Screensaver modes (/s, /p) run independently and never activate/interfere with an existing Dashboard.
        if (launch.Command == ScreensaverCommand.StartFullScreen)
        {
            var mediaPath = !string.IsNullOrWhiteSpace(settings.ScreensaverMediaPath)
                ? settings.ScreensaverMediaPath
                : settings.VideoPath;

            var validation = WindowsScreensaverService.ValidateMediaForScreensaver(mediaPath);
            if (!validation.IsValid || string.IsNullOrWhiteSpace(validation.NormalizedPath))
            {
                AppLogger.Warn("Screensaver", $"Cannot start /s screensaver: {validation.Message}");
                Shutdown(0);
                return;
            }

            var monitors = MonitorManagerService.GetMonitors();
            if (monitors.Count <= 1)
            {
                var saver = new PlaybackWindow(validation.NormalizedPath, PlaybackMode.ScreensaverFull, settings);
                MainWindow = saver;
                saver.Closed += (_, _) => Shutdown(0);
                saver.Show();
            }
            else
            {
                var saverWindows = new List<(PlaybackWindow Window, MonitorDisplayInfo Monitor)>();
                bool shuttingDown = false;
                foreach (var mon in monitors)
                {
                    var w = new PlaybackWindow(validation.NormalizedPath, PlaybackMode.ScreensaverFull, settings);
                    saverWindows.Add((w, mon));
                    w.Closed += (_, _) =>
                    {
                        if (shuttingDown) return;
                        shuttingDown = true;
                        foreach (var other in saverWindows)
                        {
                            if (!ReferenceEquals(other.Window, w))
                            {
                                try { other.Window.Close(); } catch { }
                            }
                        }
                        Shutdown(0);
                    };
                }

                MainWindow = saverWindows[0].Window;
                foreach (var (w, mon) in saverWindows)
                {
                    w.Show();
                    var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
                    NativeMethods.SetWindowPos(
                        hwnd,
                        IntPtr.Zero,
                        mon.X,
                        mon.Y,
                        mon.Width,
                        mon.Height,
                        NativeMethods.SWP_NOZORDER | NativeMethods.SWP_SHOWWINDOW);
                }
            }
            return;
        }

        if (launch.Command == ScreensaverCommand.Preview)
        {
            if (launch.PreviewHwnd == IntPtr.Zero || !NativeMethods.IsWindow(launch.PreviewHwnd))
            {
                AppLogger.Warn("Screensaver", $"Cannot start /p preview: invalid preview parent HWND 0x{launch.PreviewHwnd.ToInt64():X}.");
                Shutdown(1);
                return;
            }

            var mediaPath = !string.IsNullOrWhiteSpace(settings.ScreensaverMediaPath)
                ? settings.ScreensaverMediaPath
                : settings.VideoPath;

            var validation = WindowsScreensaverService.ValidateMediaForScreensaver(mediaPath);
            if (!validation.IsValid || string.IsNullOrWhiteSpace(validation.NormalizedPath))
            {
                AppLogger.Warn("Screensaver", $"Cannot start /p preview: {validation.Message}");
                Shutdown(0);
                return;
            }

            var preview = new PlaybackWindow(
                validation.NormalizedPath,
                PlaybackMode.ScreensaverMiniPreview,
                settings,
                previewParentHwnd: launch.PreviewHwnd);
            MainWindow = preview;
            preview.Closed += (_, _) => Shutdown(0);
            preview.Show();
            return;
        }

        // Normal & /c configuration modes enforce single-instance dashboard behavior.
        _singleInstance = new SingleInstanceService();
        if (!_singleInstance.TryAcquirePrimary(
            onActivateRequested: () => Dispatcher.BeginInvoke(ActivateExistingMainWindow),
            onStopAndExitRequested: () => Dispatcher.BeginInvoke(StopAndExitFromPipe)))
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

        _ = Task.Run(() =>
        {
            try
            {
                VlcEngineService.GetOrCreate(settings.HardwareAcceleration);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Startup", $"Background LibVLC pre-warm failed: {ex.Message}");
            }
        });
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

    private async void StopAndExitFromPipe()
    {
        if (MainWindow is MainWindow mw)
        {
            await mw.StopWallpaperAsync(restorePreviousWallpaper: true, forceShutdownVlc: true);
        }
        Shutdown(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        foreach (var pw in Windows.OfType<PlaybackWindow>().ToList())
        {
            try { pw.StopPlayback(); pw.Close(); } catch { }
        }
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

    private void RunBenchmarkMode(string[] args)
    {
        string videoPath = "";
        int durationSec = 20;
        string profile = "Auto";
        string outPath = Path.Combine(Path.GetTempPath(), $"motionlock_bench_{Environment.ProcessId}.json");

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].Equals("--benchmark", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                videoPath = args[++i];
            else if (args[i].Equals("--duration", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length && int.TryParse(args[i + 1], out int d))
            { durationSec = Math.Clamp(d, 5, 300); i++; }
            else if (args[i].Equals("--profile", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                profile = args[++i];
            else if (args[i].Equals("--out", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                outPath = args[++i];
        }

        if (string.IsNullOrWhiteSpace(videoPath) || !File.Exists(videoPath))
        {
            AppLogger.Error("Benchmark", "Benchmark aborted: invalid video path.");
            Shutdown(2);
            return;
        }

        var dispDiag = DisplayCapabilityDiagnostics.Inspect();
        var benchSettings = new Models.AppSettings
        {
            AdaptiveProfile = profile,
            AdaptiveManualOverride = profile.Equals("Manual", StringComparison.OrdinalIgnoreCase),
            HardwareAcceleration = true,
            Muted = true,
            Loop = true,
            AllowDesktopFallback = false
        };

        void WriteBlockerAndExit(string blocker, string hostMode, bool parentVerified)
        {
            var payload = new
            {
                VerificationStatus = "Blocked_NotPhysicalOrNoWorkerW",
                DesktopSession = $"{dispDiag.WindowStationName}\\{dispDiag.DesktopName}",
                IsPhysicalWinSta0Default = dispDiag.IsPhysicalInteractiveSession,
                ActiveHostMode = hostMode,
                DesktopParentVerified = parentVerified,
                Blocker = blocker
            };
            var dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(outPath, System.Text.Json.JsonSerializer.Serialize(payload, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            Shutdown(3);
        }

        if (!dispDiag.IsPhysicalInteractiveSession)
        {
            WriteBlockerAndExit(
                $"Current session '{dispDiag.WindowStationName}\\{dispDiag.DesktopName}' is not physical 'WinSta0\\Default'. Refusing to substitute standalone HWND PlaybackWindow.",
                DesktopHostMode.None.ToString(),
                parentVerified: false);
            return;
        }

        var benchProc = System.Diagnostics.Process.GetCurrentProcess();
        int startHandles = benchProc.HandleCount;

        var win = new PlaybackWindow(videoPath, PlaybackMode.DesktopWallpaper, benchSettings);
        MainWindow = win;

        var measureTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(durationSec) };
        var startupTimeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
        bool finished = false;
        bool parentVerified = false;

        void FinishBenchmark()
        {
            if (finished) return;
            finished = true;
            measureTimer.Stop();
            startupTimeout.Stop();

            var eval = win.LastAdaptiveEvaluation;
            bool hwConfirmed = VlcEngineService.HardwareDecodeState == HardwareDecodeRuntimeState.Active;
            benchProc.Refresh();
            int endHandles = benchProc.HandleCount;
            var payload = new
            {
                VerificationStatus = (dispDiag.IsPhysicalInteractiveSession && win.ActiveHostMode == DesktopHostMode.WorkerW && parentVerified)
                    ? "Physical_Measured"
                    : "Blocked_NotPhysicalOrNoWorkerW",
                DesktopSession = $"{dispDiag.WindowStationName}\\{dispDiag.DesktopName}",
                IsPhysicalWinSta0Default = dispDiag.IsPhysicalInteractiveSession,
                ActiveHostMode = win.ActiveHostMode.ToString(),
                DesktopParentVerified = parentVerified,
                Profile = profile,
                PlaybackState = win.CurrentState.ToString(),
                UseHardwareDecode = eval?.UseHardwareDecode,
                HardwareDecodeRuntimeState = VlcEngineService.HardwareDecodeState.ToString(),
                SelectedDecoderName = VlcEngineService.SelectedDecoderName,
                SelectedVoutName = VlcEngineService.SelectedVoutName,
                HardwareDecodingConfirmedAtRuntime = hwConfirmed,
                RecentDecoderLogs = VlcEngineService.GetRecentDecoderLogs(),
                TargetFpsCap = eval?.TargetFpsCap,
                ActiveMediaOptions = win.ActiveMediaOptions,
                VlcInitMs = win.VlcInitMs,
                FirstFrameLatencyMs = win.FirstFrameLatencyMs,
                PlaybackStartupMs = win.PlaybackStartupMs,
                LastRecoveryLatencyMs = win.LastRecoveryLatencyMs,
                DecodedVideoFrames = win.ObservedDecodedFrames,
                DisplayedPictures = win.ObservedDisplayedFrames,
                LostPictures = win.ObservedDroppedFrames,
                AvgDecodedFps = win.AvgDecodedFps,
                MinDecodedFps = win.MinDecodedFps,
                MaxDecodedFps = win.MaxDecodedFps,
                AvgDisplayedFps = win.AvgDisplayedFps,
                MinDisplayedFps = win.MinDisplayedFps,
                MaxDisplayedFps = win.MaxDisplayedFps,
                AvgFrameIntervalMs = win.AvgFrameIntervalMs,
                P95FrameIntervalMs = win.P95FrameIntervalMs,
                FrameLossPercent = win.FrameLossPercent,
                DesktopCompositionFps = "Unavailable (LibVLC HWND presenter does not expose DWM composition timestamps)",
                ProcessHandleCountStart = startHandles,
                ProcessHandleCountEnd = endHandles,
                ProcessHandleDelta = endHandles - startHandles,
                ProcessWorkingSetMb = Math.Round(benchProc.WorkingSet64 / (1024.0 * 1024.0), 2),
                ProcessPrivateBytesMb = Math.Round(benchProc.PrivateMemorySize64 / (1024.0 * 1024.0), 2),
                ProcessCpuSeconds = Math.Round(benchProc.TotalProcessorTime.TotalSeconds, 3)
            };

            var dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(outPath, System.Text.Json.JsonSerializer.Serialize(payload, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));

            win.Close();
            Shutdown(0);
        }

        win.PlaybackStateChanged += (state, _) =>
        {
            if (state == VideoPlaybackState.Playing && !measureTimer.IsEnabled && !finished)
            {
                startupTimeout.Stop();
                measureTimer.Start();
            }
            else if (state == VideoPlaybackState.Failed && !finished)
            {
                FinishBenchmark();
            }
        };

        measureTimer.Tick += (_, _) => FinishBenchmark();
        startupTimeout.Tick += (_, _) => FinishBenchmark();

        win.Show();
        var attach = win.AttachToDesktop(allowFallbackOverride: false);
        var hwnd = new System.Windows.Interop.WindowInteropHelper(win).Handle;
        parentVerified = attach.Success &&
                         attach.Mode == DesktopHostMode.WorkerW &&
                         attach.HostHandle != IntPtr.Zero &&
                         NativeMethods.GetParent(hwnd) == attach.HostHandle;

        if (!parentVerified)
        {
            win.Close();
            WriteBlockerAndExit(
                $"WorkerW attachment failed or parent mismatch (Mode={attach.Mode}, Message={attach.Message}).",
                attach.Mode.ToString(),
                parentVerified: false);
            return;
        }

        startupTimeout.Start();
    }

    private void RunStabilityTestMode(string[] args)
    {
        string videoA = "";
        string videoB = "";
        int durationSec = 600;
        string outPath = Path.Combine(Path.GetTempPath(), $"motionlock_stability_{Environment.ProcessId}.json");

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].Equals("--video-a", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                videoA = args[++i];
            else if (args[i].Equals("--video-b", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                videoB = args[++i];
            else if (args[i].Equals("--duration", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length && int.TryParse(args[i + 1], out int d))
            { durationSec = Math.Clamp(d, 30, 3600); i++; }
            else if (args[i].Equals("--out", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                outPath = args[++i];
        }

        var dispDiag = DisplayCapabilityDiagnostics.Inspect();
        long totalDecoded = 0, totalDisplayed = 0, totalLost = 0;
        int pauseResumeCycles = 0, mediaSwitches = 0, stopRestartCycles = 0, minimizeRestoreCycles = 0;
        int elapsedSec = 0;
        var errors = new List<string>();
        PlaybackWindow? activeWin = null;
        bool resultWritten = false;

        void WriteStabilityResult(string verificationStatus, string? blocker = null)
        {
            if (resultWritten) return;
            resultWritten = true;
            if (activeWin is not null)
            {
                totalDecoded += activeWin.ObservedDecodedFrames;
                totalDisplayed += activeWin.ObservedDisplayedFrames;
                totalLost += activeWin.ObservedDroppedFrames;
            }

            var result = new
            {
                VerificationStatus = verificationStatus,
                DesktopSession = $"{dispDiag.WindowStationName}\\{dispDiag.DesktopName}",
                IsPhysicalWinSta0Default = dispDiag.IsPhysicalInteractiveSession,
                ActiveHostMode = (activeWin?.ActiveHostMode ?? DesktopHostMode.None).ToString(),
                DesktopParentVerified = activeWin is not null && activeWin.ActiveHostMode == DesktopHostMode.WorkerW,
                DurationSeconds = durationSec,
                ElapsedSeconds = elapsedSec,
                PauseResumeCycles = pauseResumeCycles,
                MediaSwitches = mediaSwitches,
                StopRestartCycles = stopRestartCycles,
                MinimizeRestoreCycles = minimizeRestoreCycles,
                TotalDecodedFrames = totalDecoded,
                TotalDisplayedPictures = totalDisplayed,
                TotalLostPictures = totalLost,
                HardwareDecodeRuntimeState = VlcEngineService.HardwareDecodeState.ToString(),
                SelectedDecoderName = string.IsNullOrWhiteSpace(VlcEngineService.SelectedDecoderName) ? "N/A (not initialized)" : VlcEngineService.SelectedDecoderName,
                SelectedVoutName = string.IsNullOrWhiteSpace(VlcEngineService.SelectedVoutName) ? "N/A (not initialized)" : VlcEngineService.SelectedVoutName,
                Blocker = blocker ?? "None",
                Errors = errors,
                RecentDecoderLogs = VlcEngineService.GetRecentDecoderLogs()
            };

            var dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(outPath, System.Text.Json.JsonSerializer.Serialize(result, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }

        if (string.IsNullOrWhiteSpace(videoA) || !File.Exists(videoA))
        {
            AppLogger.Error("StabilityTest", "Aborted: invalid --video-a path.");
            errors.Add("Invalid --video-a path.");
            WriteStabilityResult("Failed_InvalidInput", "Invalid --video-a path.");
            Shutdown(2);
            return;
        }
        if (string.IsNullOrWhiteSpace(videoB) || !File.Exists(videoB))
            videoB = videoA;

        if (!dispDiag.IsPhysicalInteractiveSession)
        {
            WriteStabilityResult(
                "Blocked_NotPhysicalOrNoWorkerW",
                $"Current session '{dispDiag.WindowStationName}\\{dispDiag.DesktopName}' is not physical 'WinSta0\\Default'. Refusing standalone fallback.");
            Shutdown(3);
            return;
        }

        var settings = new Models.AppSettings
        {
            AdaptiveProfile = "Auto",
            HardwareAcceleration = true,
            Muted = true,
            Loop = true,
            AllowDesktopFallback = false
        };

        var hostDummy = new Window
        {
            Title = "MotionLock Stability Controller",
            Width = 360,
            Height = 140,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowInTaskbar = true
        };
        MainWindow = hostDummy;
        hostDummy.Closed += (_, _) =>
        {
            if (!resultWritten)
            {
                errors.Add("Stability controller window closed before target duration elapsed.");
                WriteStabilityResult("Failed_Interrupted", "Stability controller window closed before target duration elapsed.");
            }
        };
        hostDummy.Show();

        PlaybackWindow? AttachStrictWorkerW(string mediaPath)
        {
            var w = new PlaybackWindow(mediaPath, PlaybackMode.DesktopWallpaper, settings);
            w.PlaybackStateChanged += (st, msg) =>
            {
                if (st == VideoPlaybackState.Failed)
                    errors.Add(AppLogger.RedactPersonalPaths(msg));
            };
            w.Show();
            var attach = w.AttachToDesktop(allowFallbackOverride: false);
            var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            bool ok = attach.Success && attach.Mode == DesktopHostMode.WorkerW &&
                      attach.HostHandle != IntPtr.Zero && NativeMethods.GetParent(hwnd) == attach.HostHandle;
            if (!ok)
            {
                w.Close();
                return null;
            }
            return w;
        }

        activeWin = AttachStrictWorkerW(videoA);
        if (activeWin is null)
        {
            errors.Add("Initial WorkerW attachment failed or parent HWND mismatch.");
            WriteStabilityResult("Blocked_NotPhysicalOrNoWorkerW", "Initial WorkerW attachment failed or parent HWND mismatch.");
            hostDummy.Close();
            Shutdown(3);
            return;
        }

        int pauseAt = Math.Max(10, (int)(durationSec * 0.25));
        int resumeAt = pauseAt + 5;
        int switchAt = Math.Max(resumeAt + 10, (int)(durationSec * 0.50));
        int stopAt = Math.Max(switchAt + 10, (int)(durationSec * 0.65));
        int restartAt = stopAt + 3;
        int min1At = Math.Max(restartAt + 5, (int)(durationSec * 0.75));

        var loopTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        loopTimer.Tick += (_, _) =>
        {
            elapsedSec++;
            if (activeWin is not null)
            {
                if (elapsedSec == pauseAt)
                {
                    activeWin.PausePlayback();
                }
                else if (elapsedSec == resumeAt)
                {
                    activeWin.ResumePlayback();
                    pauseResumeCycles++;
                }
                else if (elapsedSec == switchAt)
                {
                    totalDecoded += activeWin.ObservedDecodedFrames;
                    totalDisplayed += activeWin.ObservedDisplayedFrames;
                    totalLost += activeWin.ObservedDroppedFrames;
                    activeWin.Close();
                    activeWin = AttachStrictWorkerW(videoB);
                    if (activeWin is null)
                        errors.Add("WorkerW attachment failed during media switch to videoB.");
                    mediaSwitches++;
                }
                else if (elapsedSec == stopAt)
                {
                    activeWin.StopPlayback();
                }
                else if (elapsedSec == restartAt)
                {
                    activeWin.RestartPlayback();
                    stopRestartCycles++;
                }
                else if (elapsedSec == min1At || elapsedSec == min1At + 4 || elapsedSec == min1At + 8)
                {
                    hostDummy.WindowState = WindowState.Minimized;
                }
                else if (elapsedSec == min1At + 2 || elapsedSec == min1At + 6 || elapsedSec == min1At + 10)
                {
                    hostDummy.WindowState = WindowState.Normal;
                    minimizeRestoreCycles++;
                }
            }

            if (elapsedSec >= durationSec)
            {
                loopTimer.Stop();
                WriteStabilityResult(errors.Count == 0 ? "Physical_Measured" : "Failed_RuntimeErrors");

                // Shutdown while playback is active
                activeWin?.Close();
                hostDummy.Close();
                Shutdown(errors.Count == 0 ? 0 : 1);
            }
        };
        loopTimer.Start();
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        AppLogger.Error("UnhandledTask", "Unobserved task exception.", e.Exception);
        e.SetObserved();
    }
}
