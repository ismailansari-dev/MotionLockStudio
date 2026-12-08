using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using MediaPlayer = LibVLCSharp.Shared.MediaPlayer;
using Microsoft.Win32;
using MotionLockStudio.Models;
using MotionLockStudio.Services;

namespace MotionLockStudio;

public enum PlaybackMode
{
    DesktopWallpaper,
    ScreensaverFull,
    ScreensaverMiniPreview
}

public enum VideoPlaybackState
{
    Stopped,
    Playing,
    Paused,
    Failed
}

public partial class PlaybackWindow : Window
{
    private readonly string _videoPath;
    private readonly PlaybackMode _mode;
    private readonly IDesktopHostService _desktopHost;
    private readonly IntPtr _previewParentHwnd;
    private readonly Rect? _targetBounds;
    private bool _previewAttached;

    private AppSettings _settings;
    private DesktopHostMode _activeHostMode = DesktopHostMode.None;
    private IntPtr _hostHandle = IntPtr.Zero;
    private bool _attached;
    private bool _disposed;

    private readonly object _playerLock = new();
    private MediaPlayer? _mediaPlayer;
    private Media? _currentMedia;
    private bool _isPhoto;
    private bool _pauseRequestedDuringStartup;
    private int _recoveryAttempts;
    private int _recoveryInProgress;
    private const int MaxRecoveryAttempts = 2;
    private readonly MotionLockAdaptiveEngine _adaptiveEngine = new();
    private DispatcherTimer? _statsTimer;
    private long _lastDecodedVideo;
    private long _lastDisplayedPictures;
    private DateTime _lastStatsSampleUtc;
    private DateTime _playStartRequestedUtc;
    private DateTime _playInvokedUtc;
    private DateTime _recoveryStartedUtc;
    private readonly List<double> _decodedFpsWindows = new();
    private readonly List<double> _displayedFpsWindows = new();

    private Point _initialMouse;
    private bool _hasInitialMouse;
    private DispatcherTimer? _inputGuard;
    private DispatcherTimer? _previewHostWatchTimer;
    private DateTime _openedUtc;

    public VideoPlaybackState CurrentState { get; private set; } = VideoPlaybackState.Stopped;
    public PlaybackMode Mode => _mode;
    public string VideoPath => _videoPath;
    public DesktopHostMode ActiveHostMode => _activeHostMode;
    public IntPtr DesktopHostHandle => _hostHandle;
    public AdaptiveEvaluation? LastAdaptiveEvaluation { get; private set; }
    public IReadOnlyList<string> ActiveMediaOptions { get; private set; } = Array.Empty<string>();
    public bool IsHardwareDecodeActive => CurrentState == VideoPlaybackState.Playing &&
                                          VlcEngineService.HardwareDecodeState == HardwareDecodeRuntimeState.Active;
    public double ObservedFps { get; private set; }
    public double ObservedDecodedFps { get; private set; }
    public long ObservedDecodedFrames { get; private set; }
    public long ObservedDisplayedFrames { get; private set; }
    public long ObservedDroppedFrames { get; private set; }
    public double AvgDisplayedFps => _displayedFpsWindows.Count > 0 ? Math.Round(_displayedFpsWindows.Average(), 2) : 0;
    public double MinDisplayedFps => _displayedFpsWindows.Count > 0 ? Math.Round(_displayedFpsWindows.Min(), 2) : 0;
    public double MaxDisplayedFps => _displayedFpsWindows.Count > 0 ? Math.Round(_displayedFpsWindows.Max(), 2) : 0;
    public double AvgDecodedFps => _decodedFpsWindows.Count > 0 ? Math.Round(_decodedFpsWindows.Average(), 2) : 0;
    public double MinDecodedFps => _decodedFpsWindows.Count > 0 ? Math.Round(_decodedFpsWindows.Min(), 2) : 0;
    public double MaxDecodedFps => _decodedFpsWindows.Count > 0 ? Math.Round(_decodedFpsWindows.Max(), 2) : 0;
    public double AvgFrameIntervalMs => AvgDisplayedFps > 0 ? Math.Round(1000.0 / AvgDisplayedFps, 2) : 0;
    public double P95FrameIntervalMs
    {
        get
        {
            var intervals = _displayedFpsWindows.Where(f => f > 0).Select(f => 1000.0 / f).OrderBy(v => v).ToList();
            if (intervals.Count == 0) return 0;
            int idx = Math.Clamp((int)Math.Ceiling(intervals.Count * 0.95) - 1, 0, intervals.Count - 1);
            return Math.Round(intervals[idx], 2);
        }
    }
    public double FrameLossPercent => (ObservedDisplayedFrames + ObservedDroppedFrames) > 0
        ? Math.Round(ObservedDroppedFrames * 100.0 / (ObservedDisplayedFrames + ObservedDroppedFrames), 2)
        : 0;
    public long? PlaybackStartupMs { get; private set; }
    public long? VlcInitMs { get; private set; }
    public long? FirstFrameLatencyMs { get; private set; }
    public long? LastRecoveryLatencyMs { get; private set; }
    public uint NaturalWidth { get; private set; }
    public uint NaturalHeight { get; private set; }
    public TimeSpan NaturalDuration { get; private set; }

    public event Action<VideoPlaybackState, string>? PlaybackStateChanged;
    public event Action<uint, uint, TimeSpan>? MetadataLoaded;

    public PlaybackWindow(
        string videoPath,
        PlaybackMode mode,
        AppSettings? settings = null,
        IDesktopHostService? desktopHost = null,
        IntPtr previewParentHwnd = default,
        Rect? targetBounds = null)
    {
        InitializeComponent();
        _videoPath = videoPath;
        _mode = mode;
        _settings = settings ?? SettingsStore.Load();
        _desktopHost = desktopHost ?? new WorkerWDesktopHostService();
        _previewParentHwnd = previewParentHwnd;
        _targetBounds = targetBounds;

        if (_mode == PlaybackMode.ScreensaverFull)
        {
            ShowActivated = true;
            Focusable = true;
            Topmost = true;
            if (_targetBounds is { } b && b.Width > 0 && b.Height > 0)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = b.Left;
                Top = b.Top;
                Width = b.Width;
                Height = b.Height;
                WindowState = WindowState.Normal;
            }
            else
            {
                WindowState = WindowState.Maximized;
            }
            Cursor = Cursors.None;
            PlayerView.Cursor = Cursors.None;
            InputOverlay.Cursor = Cursors.None;
            InputOverlay.Visibility = Visibility.Visible;
            InputOverlay.Focusable = true;
            InputOverlay.MouseMove += OnUserMouseMove;
            InputOverlay.MouseDown += OnUserMouseDown;
            ComponentDispatcher.ThreadFilterMessage += OnThreadFilterMessage;
        }
        else if (_mode == PlaybackMode.ScreensaverMiniPreview)
        {
            ShowActivated = false;
            Focusable = false;
            ShowInTaskbar = false;
        }

        Loaded += OnWindowLoaded;
        SizeChanged += (_, _) => ApplyVideoScaling();
        DpiChanged += (_, _) => UpdateDisplayBoundsAndScaling();
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        KeyDown += OnUserKeyDown;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (_mode == PlaybackMode.ScreensaverMiniPreview && _previewParentHwnd != IntPtr.Zero)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (!NativeMethods.IsWindow(_previewParentHwnd) || !_desktopHost.AttachToPreviewHost(hwnd, _previewParentHwnd))
            {
                AppLogger.Warn("Screensaver", $"Preview parent HWND 0x{_previewParentHwnd.ToInt64():X} is invalid or failed attachment.");
                Dispatcher.BeginInvoke(Close);
                return;
            }
            _previewAttached = true;
            HwndSource.FromHwnd(hwnd)?.AddHook(PreviewHwndProc);
        }
    }

    private IntPtr PreviewHwndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_CLOSE = 0x0010;
        const int WM_DESTROY = 0x0002;
        const int WM_NCDESTROY = 0x0082;
        if ((msg == WM_CLOSE || msg == WM_DESTROY || msg == WM_NCDESTROY) && !_disposed)
        {
            Dispatcher.BeginInvoke(() =>
            {
                Close();
                if (_mode == PlaybackMode.ScreensaverMiniPreview && Application.Current?.MainWindow == this)
                {
                    Application.Current.Shutdown(0);
                }
            });
        }
        return IntPtr.Zero;
    }

    private void StartPreviewHostWatcher()
    {
        if (_mode != PlaybackMode.ScreensaverMiniPreview || _previewParentHwnd == IntPtr.Zero)
            return;

        _previewHostWatchTimer?.Stop();
        _previewHostWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _previewHostWatchTimer.Tick += (_, _) =>
        {
            if (_disposed)
            {
                _previewHostWatchTimer?.Stop();
                return;
            }
            if (!NativeMethods.IsWindow(_previewParentHwnd))
            {
                _previewHostWatchTimer?.Stop();
                AppLogger.Info("Screensaver", $"Preview parent HWND 0x{_previewParentHwnd.ToInt64():X} closed; shutting down preview.");
                Close();
                if (Application.Current?.MainWindow == this)
                {
                    Application.Current.Shutdown(0);
                }
            }
        };
        _previewHostWatchTimer.Start();
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        _openedUtc = DateTime.UtcNow;

        if (_mode == PlaybackMode.ScreensaverFull)
        {
            _hasInitialMouse = false;
            _inputGuard = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
            _inputGuard.Tick += (_, _) =>
            {
                _inputGuard?.Stop();
                if (NativeMethods.GetCursorPos(out var pt))
                {
                    _initialMouse = new Point(pt.X, pt.Y);
                    _hasInitialMouse = true;
                }
            };
            _inputGuard.Start();

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
                NativeMethods.SetForegroundWindow(hwnd);
            Activate();
            Focus();
        }
        else if (_mode == PlaybackMode.ScreensaverMiniPreview && _previewParentHwnd != IntPtr.Zero)
        {
            if (!_previewAttached)
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                _previewAttached = _desktopHost.AttachToPreviewHost(hwnd, _previewParentHwnd);
            }
            StartPreviewHostWatcher();
        }

        StartMediaPlayback();
    }

    private async void StartMediaPlayback()
    {
        if (string.IsNullOrWhiteSpace(_videoPath) || !File.Exists(_videoPath))
        {
            ShowMediaError("The selected media file could not be found on disk.");
            return;
        }

        if (MediaLibraryService.IsPhotoFile(_videoPath))
        {
            _isPhoto = true;
            try
            {
                ErrorOverlay.Visibility = Visibility.Collapsed;
                PlayerView.Visibility = Visibility.Collapsed;
                PhotoView.Visibility = Visibility.Visible;

                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(Path.GetFullPath(_videoPath), UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();

                PhotoView.Source = bmp;
                PhotoView.Stretch = VideoScalingService.ParseMode(_settings.VideoStretchMode) == VideoScalingMode.Uniform
                    ? Stretch.Uniform
                    : Stretch.UniformToFill;

                SetState(VideoPlaybackState.Playing, $"Displaying {Path.GetFileName(_videoPath)}");
                return;
            }
            catch (Exception ex)
            {
                AppLogger.Error("PhotoEngine", "Failed to load photo.", ex);
                ShowMediaError($"Unable to display photo: {ex.Message}");
                return;
            }
        }

        var validation = VideoValidationService.Validate(_videoPath);
        if (!validation.IsValid || validation.NormalizedPath is null)
        {
            ShowMediaError(validation.ErrorMessage);
            return;
        }

        try
        {
            ErrorOverlay.Visibility = Visibility.Collapsed;
            _adaptiveEngine.BeginMedia(validation.NormalizedPath);
            _recoveryAttempts = 0;
            Interlocked.Exchange(ref _recoveryInProgress, 0);
            _playStartRequestedUtc = DateTime.UtcNow;

            var adaptive = _adaptiveEngine.Evaluate(_settings, isPaused: false);
            LastAdaptiveEvaluation = adaptive;
            VlcEngineService.ResetDecoderTelemetry(adaptive.UseHardwareDecode, adaptive.HardwareDecodeSupported);
            ActiveMediaOptions = MotionLockAdaptiveEngine.BuildLibVlcMediaOptions(adaptive);
            var vlcStartUtc = DateTime.UtcNow;
            var libVlc = await Task.Run(() => VlcEngineService.GetOrCreate(adaptive.UseHardwareDecode));
            if (_disposed) return;
            VlcInitMs = Math.Max(0, (long)(DateTime.UtcNow - vlcStartUtc).TotalMilliseconds);

            var mp = new MediaPlayer(libVlc);
            VlcEngineService.RegisterActivePlayer();
            mp.Playing += OnMediaPlaying;
            mp.EncounteredError += OnMediaError;
            mp.EndReached += OnMediaEndReached;

            var media = CreateConfiguredMedia(libVlc, validation.NormalizedPath, adaptive);

            lock (_playerLock)
            {
                if (_disposed)
                {
                    mp.Playing -= OnMediaPlaying;
                    mp.EncounteredError -= OnMediaError;
                    mp.EndReached -= OnMediaEndReached;
                    mp.Dispose();
                    media.Dispose();
                    VlcEngineService.UnregisterActivePlayer();
                    return;
                }
                _mediaPlayer = mp;
                _currentMedia = media;
            }

            PlayerView.MediaPlayer = mp;
            ApplySettings(_settings);

            _playInvokedUtc = DateTime.UtcNow;
            if (!mp.Play(media))
            {
                ShowMediaError("LibVLC could not start playback for the selected video.");
                return;
            }

            StartStatsMonitor();
            SetState(VideoPlaybackState.Playing, $"Playing {validation.FileName}");
            if (_pauseRequestedDuringStartup)
            {
                _pauseRequestedDuringStartup = false;
                PausePlayback();
            }
            AppLogger.Info("VideoEngine", $"Started LibVLC playback ({_mode}, hw={adaptive.UseHardwareDecode}, cap={adaptive.TargetFpsCap}): {validation.FileName}");
        }
        catch (Exception ex)
        {
            AppLogger.Error("VideoEngine", "Failed to initialize LibVLC playback.", ex);
            ShowMediaError($"Unable to start video playback: {ex.Message}");
        }
    }

    private void OnMediaPlaying(object? sender, EventArgs e)
    {
        var mp = _mediaPlayer;
        if (_disposed || mp is null) return;
        uint w = 0, h = 0;
        mp.Size(0, ref w, ref h);
        var duration = mp.Length > 0 ? TimeSpan.FromMilliseconds(mp.Length) : TimeSpan.Zero;
        if (PlaybackStartupMs is null && _playStartRequestedUtc != default)
        {
            var nowUtc = DateTime.UtcNow;
            PlaybackStartupMs = Math.Max(0, (long)(nowUtc - _playStartRequestedUtc).TotalMilliseconds);
            if (_playInvokedUtc != default)
            {
                FirstFrameLatencyMs = Math.Max(0, (long)(nowUtc - _playInvokedUtc).TotalMilliseconds);
            }
            AppLogger.Info("VideoEngine", $"Startup breakdown: TotalStartupMs={PlaybackStartupMs}ms, VlcInitMs={VlcInitMs ?? -1}ms, FirstFrameLatencyMs={FirstFrameLatencyMs ?? -1}ms");
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            NaturalWidth = w;
            NaturalHeight = h;
            NaturalDuration = duration;
            ApplyVideoScaling();
            MetadataLoaded?.Invoke(w, h, duration);
            AppLogger.Info("VideoEngine", $"Media playing: {w}x{h}, duration={duration:hh\\:mm\\:ss}");
        });
    }

    private void OnMediaEndReached(object? sender, EventArgs e)
    {
        if (_mode == PlaybackMode.DesktopWallpaper && !_settings.Loop)
        {
            Dispatcher.BeginInvoke(() => SetState(VideoPlaybackState.Stopped, "Playback finished."));
            return;
        }

        // Fallback loop restart if repeat count completes.
        if (_currentMedia is not null && _mediaPlayer is not null && !_disposed)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                if (!_disposed && _mediaPlayer is not null && _currentMedia is not null)
                    _mediaPlayer.Play(_currentMedia);
            });
        }
    }

    private void OnMediaError(object? sender, EventArgs e)
    {
        AppLogger.Error("VideoEngine", "LibVLC EncounteredError event raised.");
        if (_disposed) return;

        if (!File.Exists(_videoPath))
        {
            Dispatcher.BeginInvoke(() => ShowMediaError(
                "The media file was moved or deleted from disk.\n" +
                "Select another media item or refresh My Library."));
            return;
        }

        if (_recoveryAttempts < MaxRecoveryAttempts && _mediaPlayer is not null && _currentMedia is not null)
        {
            if (Interlocked.CompareExchange(ref _recoveryInProgress, 1, 0) != 0)
                return;

            _recoveryAttempts++;
            _recoveryStartedUtc = DateTime.UtcNow;
            var eval = _adaptiveEngine.RecordDecoderFailure(_settings);
            LastAdaptiveEvaluation = eval;
            ActiveMediaOptions = MotionLockAdaptiveEngine.BuildLibVlcMediaOptions(eval);
            AppLogger.Warn("VideoEngine", $"Attempting playback recovery ({_recoveryAttempts}/{MaxRecoveryAttempts}, hw={eval.UseHardwareDecode}) for '{Path.GetFileName(_videoPath)}'.");
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    Thread.Sleep(350);
                    if (_disposed) return;

                    if (!eval.UseHardwareDecode)
                    {
                        VlcEngineService.MarkSoftwareFallback("Repeated decoder errors");
                        MediaPlayer? oldMp;
                        Media? oldMedia;
                        lock (_playerLock)
                        {
                            oldMp = _mediaPlayer;
                            oldMedia = _currentMedia;
                            _mediaPlayer = null;
                            _currentMedia = null;
                        }

                        if (oldMp is not null)
                        {
                            oldMp.Playing -= OnMediaPlaying;
                            oldMp.EncounteredError -= OnMediaError;
                            oldMp.EndReached -= OnMediaEndReached;
                            Dispatcher.Invoke(() =>
                            {
                                if (!_disposed) PlayerView.MediaPlayer = null;
                            });
                            try { oldMp.Stop(); } catch { }
                            try { oldMp.Dispose(); } catch { }
                            VlcEngineService.UnregisterActivePlayer();
                        }
                        try { oldMedia?.Dispose(); } catch { }

                        if (_disposed) return;
                        var swVlc = VlcEngineService.GetOrCreate(false);
                        var swMp = new MediaPlayer(swVlc);
                        VlcEngineService.RegisterActivePlayer();
                        swMp.Playing += OnMediaPlaying;
                        swMp.EncounteredError += OnMediaError;
                        swMp.EndReached += OnMediaEndReached;

                        var swMedia = CreateConfiguredMedia(swVlc, Path.GetFullPath(_videoPath), eval);

                        lock (_playerLock)
                        {
                            if (_disposed)
                            {
                                swMp.Playing -= OnMediaPlaying;
                                swMp.EncounteredError -= OnMediaError;
                                swMp.EndReached -= OnMediaEndReached;
                                swMp.Dispose();
                                swMedia.Dispose();
                                VlcEngineService.UnregisterActivePlayer();
                                return;
                            }
                            _mediaPlayer = swMp;
                            _currentMedia = swMedia;
                        }

                        bool started = false;
                        Dispatcher.Invoke(() =>
                        {
                            if (_disposed) return;
                            PlayerView.MediaPlayer = swMp;
                            ApplySettings(_settings);
                            started = swMp.Play(swMedia);
                        });

                        if (started && !_disposed)
                        {
                            LastRecoveryLatencyMs = Math.Max(0, (long)(DateTime.UtcNow - _recoveryStartedUtc).TotalMilliseconds);
                            var statusMsg = eval.UserNotice is not null
                                ? $"Recovered playback — {eval.UserNotice}"
                                : $"Recovered playback ({Path.GetFileName(_videoPath)}).";
                            Dispatcher.BeginInvoke(() => SetState(VideoPlaybackState.Playing, statusMsg));
                        }
                    }
                    else if (_mediaPlayer is not null && _currentMedia is not null)
                    {
                        _mediaPlayer.Stop();
                        if (_mediaPlayer.Play(_currentMedia))
                        {
                            LastRecoveryLatencyMs = Math.Max(0, (long)(DateTime.UtcNow - _recoveryStartedUtc).TotalMilliseconds);
                            var statusMsg = eval.UserNotice is not null
                                ? $"Recovered playback — {eval.UserNotice}"
                                : $"Recovered playback ({Path.GetFileName(_videoPath)}).";
                            Dispatcher.BeginInvoke(() => SetState(VideoPlaybackState.Playing, statusMsg));
                        }
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("VideoEngine", $"Playback recovery attempt failed: {ex.Message}");
                }
                finally
                {
                    Interlocked.Exchange(ref _recoveryInProgress, 0);
                }
            });
            return;
        }

        Dispatcher.BeginInvoke(() => ShowMediaError(
            "LibVLC encountered an error decoding this video file.\n" +
            "Verify the file is not corrupted and is readable."));
    }

    public DesktopAttachResult AttachToDesktop(bool? allowFallbackOverride = null)
    {
        if (_mode != PlaybackMode.DesktopWallpaper)
            return new DesktopAttachResult(false, DesktopHostMode.None, IntPtr.Zero, "Not in desktop wallpaper mode.");

        if (_attached)
            return new DesktopAttachResult(true, _activeHostMode, _hostHandle, "Already attached.");

        var hwnd = new WindowInteropHelper(this).Handle;
        var result = _desktopHost.Attach(hwnd, allowFallbackOverride ?? _settings.AllowDesktopFallback);
        if (result.Success)
        {
            _attached = true;
            _activeHostMode = result.Mode;
            _hostHandle = result.HostHandle;
            ApplyVideoScaling();
        }
        return result;
    }

    public DesktopAttachResult AttachToDesktopBounds(int x, int y, int width, int height)
    {
        if (_mode != PlaybackMode.DesktopWallpaper)
            return new DesktopAttachResult(false, DesktopHostMode.None, IntPtr.Zero, "Not in desktop wallpaper mode.");

        if (_attached)
            return new DesktopAttachResult(true, _activeHostMode, _hostHandle, "Already attached.");

        var hwnd = new WindowInteropHelper(this).Handle;
        var result = _desktopHost.AttachToBounds(hwnd, x, y, width, height, _settings.AllowDesktopFallback);
        if (result.Success)
        {
            _attached = true;
            _activeHostMode = result.Mode;
            _hostHandle = result.HostHandle;
            ApplyVideoScaling();
        }
        return result;
    }

    public void SetMuted(bool muted)
    {
        if (_mode == PlaybackMode.ScreensaverFull)
            _settings.ScreensaverMuted = muted;
        else
            _settings.Muted = muted;

        if (_mediaPlayer is null || _disposed) return;
        bool effectiveMute = _mode == PlaybackMode.ScreensaverMiniPreview || muted;
        _mediaPlayer.Mute = effectiveMute;
        _mediaPlayer.Volume = effectiveMute ? 0 : Math.Clamp(_settings.DesktopVolume, 0, 100);
    }

    public void SetVolume(int volume)
    {
        int clamped = Math.Clamp(volume, 0, 100);
        _settings.DesktopVolume = clamped;
        if (_mediaPlayer is null || _disposed) return;
        bool modeMuted = _mode == PlaybackMode.ScreensaverFull ? _settings.ScreensaverMuted : _settings.Muted;
        bool effectiveMute = _mode == PlaybackMode.ScreensaverMiniPreview || modeMuted;
        _mediaPlayer.Mute = effectiveMute;
        _mediaPlayer.Volume = effectiveMute ? 0 : clamped;
    }

    public void ApplySettings(AppSettings settings)
    {
        _settings = settings;
        if (_isPhoto)
        {
            PhotoView.Stretch = VideoScalingService.ParseMode(_settings.VideoStretchMode) == VideoScalingMode.Uniform
                ? Stretch.Uniform
                : Stretch.UniformToFill;
            return;
        }
        if (_mediaPlayer is null) return;

        bool modeMuted = _mode == PlaybackMode.ScreensaverFull ? settings.ScreensaverMuted : settings.Muted;
        var mute = _mode == PlaybackMode.ScreensaverMiniPreview || modeMuted;
        _mediaPlayer.Mute = mute;
        _mediaPlayer.Volume = mute ? 0 : Math.Clamp(settings.DesktopVolume, 0, 100);
        ApplyVideoScaling();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        Dispatcher.BeginInvoke(UpdateDisplayBoundsAndScaling);
    }

    private void UpdateDisplayBoundsAndScaling()
    {
        if (_disposed) return;
        if (_mode == PlaybackMode.DesktopWallpaper && _attached)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            _desktopHost.UpdateBounds(hwnd);
        }
        else if (_mode == PlaybackMode.ScreensaverFull)
        {
            WindowState = WindowState.Normal;
            Left = 0;
            Top = 0;
            Width = SystemParameters.PrimaryScreenWidth;
            Height = SystemParameters.PrimaryScreenHeight;
            WindowState = WindowState.Maximized;
        }
        ApplyVideoScaling();
    }

    public void ApplyVideoScaling()
    {
        if (_mediaPlayer is null || _disposed || NaturalWidth == 0 || NaturalHeight == 0)
            return;

        var dpi = VisualTreeHelper.GetDpi(this);
        int targetW = (int)Math.Round(PlayerView.ActualWidth * dpi.DpiScaleX);
        int targetH = (int)Math.Round(PlayerView.ActualHeight * dpi.DpiScaleY);

        if (targetW <= 0 || targetH <= 0)
        {
            targetW = Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN));
            targetH = Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN));
        }

        var mode = VideoScalingService.ParseMode(_settings.VideoStretchMode);
        var layout = VideoScalingService.CalculateLayout(
            (int)NaturalWidth,
            (int)NaturalHeight,
            targetW,
            targetH,
            mode);

        _mediaPlayer.Scale = 0;
        _mediaPlayer.AspectRatio = layout.LibVlcAspectRatio;
        _mediaPlayer.CropGeometry = layout.LibVlcCropGeometry;
    }

    private long _savedPositionMs;

    public long CurrentPositionMs
    {
        get
        {
            var mp = _mediaPlayer;
            if (mp is not null && !_disposed)
            {
                long t = mp.Time;
                if (t >= 0) _savedPositionMs = t;
            }
            return _savedPositionMs;
        }
    }

    public void SeekToMs(long positionMs)
    {
        if (_disposed || _isPhoto || positionMs <= 0) return;
        _savedPositionMs = positionMs;
        if (_mediaPlayer is not null)
            _mediaPlayer.Time = positionMs;
    }

    public void PausePlayback()
    {
        if (_isPhoto)
        {
            SetState(VideoPlaybackState.Paused, "Photo wallpaper paused.");
            return;
        }
        if (_disposed) return;
        if (_mediaPlayer is null)
        {
            if (CurrentState == VideoPlaybackState.Stopped)
            {
                _pauseRequestedDuringStartup = true;
                SetState(VideoPlaybackState.Paused, "Playback paused (decoding suspended).");
            }
            return;
        }
        if (CurrentState != VideoPlaybackState.Playing) return;
        _savedPositionMs = Math.Max(0, _mediaPlayer.Time);
        _statsTimer?.Stop();
        _mediaPlayer.SetPause(true);
        LastAdaptiveEvaluation = _adaptiveEngine.Evaluate(_settings, isPaused: true);
        SetState(VideoPlaybackState.Paused, "Playback paused (decoding suspended).");
    }

    public void ResumePlayback()
    {
        if (_isPhoto)
        {
            SetState(VideoPlaybackState.Playing, $"Displaying {Path.GetFileName(_videoPath)}");
            return;
        }
        if (_disposed) return;
        _pauseRequestedDuringStartup = false;
        if (_mediaPlayer is null)
        {
            if (CurrentState == VideoPlaybackState.Paused)
                SetState(VideoPlaybackState.Stopped, "Starting playback...");
            return;
        }
        LastAdaptiveEvaluation = _adaptiveEngine.Evaluate(_settings, isPaused: false, ObservedFps, 0, ObservedDroppedFrames);
        if (CurrentState == VideoPlaybackState.Paused)
        {
            _mediaPlayer.SetPause(false);
            if (_savedPositionMs > 0 && Math.Abs(_mediaPlayer.Time - _savedPositionMs) > 1500)
                _mediaPlayer.Time = _savedPositionMs;
            _statsTimer?.Start();
            SetState(VideoPlaybackState.Playing, "Playback resumed.");
        }
        else if (CurrentState == VideoPlaybackState.Stopped && _currentMedia is not null)
        {
            if (_mediaPlayer.Play(_currentMedia))
            {
                _statsTimer?.Start();
                SetState(VideoPlaybackState.Playing, "Playback resumed.");
            }
        }
    }

    public void RestartPlayback()
    {
        if (_disposed) return;
        if (_isPhoto)
        {
            StartMediaPlayback();
            return;
        }
        if (_mediaPlayer is null) return;
        if (CurrentState == VideoPlaybackState.Failed)
        {
            _recoveryAttempts = 0;
            if (_currentMedia is not null && File.Exists(_videoPath) && _mediaPlayer.Play(_currentMedia))
            {
                ErrorOverlay.Visibility = Visibility.Collapsed;
                SetState(VideoPlaybackState.Playing, "Playback restarted.");
            }
            return;
        }

        _mediaPlayer.Time = 0;
        if (CurrentState == VideoPlaybackState.Paused)
            _mediaPlayer.SetPause(false);
        else if (CurrentState == VideoPlaybackState.Stopped && _currentMedia is not null)
            _mediaPlayer.Play(_currentMedia);

        SetState(VideoPlaybackState.Playing, "Playback restarted.");
    }

    public void StopPlayback()
    {
        try
        {
            _mediaPlayer?.Stop();
            SetState(VideoPlaybackState.Stopped, "Playback stopped.");
        }
        catch (Exception ex)
        {
            AppLogger.Warn("VideoEngine", $"Error stopping playback: {ex.Message}");
        }
    }

    private void ShowMediaError(string message)
    {
        InputOverlay.Visibility = Visibility.Visible;
        ErrorText.Text = message;
        ErrorOverlay.Visibility = Visibility.Visible;
        SetState(VideoPlaybackState.Failed, message);
    }

    private void SetState(VideoPlaybackState state, string statusMessage)
    {
        CurrentState = state;
        PlaybackStateChanged?.Invoke(state, statusMessage);
    }

    private void OnThreadFilterMessage(ref MSG msg, ref bool handled)
    {
        if (_mode != PlaybackMode.ScreensaverFull || _disposed) return;

        const int WM_KEYDOWN = 0x0100;
        const int WM_SYSKEYDOWN = 0x0104;
        const int WM_MOUSEMOVE = 0x0200;
        const int WM_LBUTTONDOWN = 0x0201;
        const int WM_RBUTTONDOWN = 0x0204;
        const int WM_MBUTTONDOWN = 0x0207;
        const int VK_ESCAPE = 0x1B;

        if (msg.message == WM_KEYDOWN || msg.message == WM_SYSKEYDOWN)
        {
            if (msg.wParam.ToInt32() == VK_ESCAPE || _inputGuard?.IsEnabled != true)
            {
                handled = true;
                Close();
            }
            return;
        }

        if (msg.message == WM_LBUTTONDOWN || msg.message == WM_RBUTTONDOWN || msg.message == WM_MBUTTONDOWN)
        {
            if ((DateTime.UtcNow - _openedUtc).TotalMilliseconds >= 250)
            {
                handled = true;
                Close();
            }
            return;
        }

        if (msg.message == WM_MOUSEMOVE && _inputGuard?.IsEnabled != true)
        {
            if (NativeMethods.GetCursorPos(out var pt))
            {
                if (!_hasInitialMouse)
                {
                    _initialMouse = new Point(pt.X, pt.Y);
                    _hasInitialMouse = true;
                    return;
                }

                if (Math.Abs(pt.X - _initialMouse.X) > 12 || Math.Abs(pt.Y - _initialMouse.Y) > 12)
                {
                    handled = true;
                    Close();
                }
            }
        }
    }

    private void OnUserKeyDown(object sender, KeyEventArgs e)
    {
        if (_mode != PlaybackMode.ScreensaverFull) return;

        if (e.Key == Key.Escape)
        {
            Close();
            return;
        }

        if (_inputGuard?.IsEnabled != true)
            Close();
    }

    private void OnUserMouseMove(object sender, MouseEventArgs e)
    {
        if (_mode != PlaybackMode.ScreensaverFull || _inputGuard?.IsEnabled == true)
            return;

        if (!NativeMethods.GetCursorPos(out var pt))
            return;

        var current = new Point(pt.X, pt.Y);
        if (!_hasInitialMouse)
        {
            _initialMouse = current;
            _hasInitialMouse = true;
            return;
        }

        if (Math.Abs(current.X - _initialMouse.X) > 12 ||
            Math.Abs(current.Y - _initialMouse.Y) > 12)
        {
            Close();
        }
    }

    private void OnUserMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_mode != PlaybackMode.ScreensaverFull) return;
        if ((DateTime.UtcNow - _openedUtc).TotalMilliseconds < 250) return;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_disposed)
        {
            base.OnClosed(e);
            return;
        }
        _disposed = true;

        try
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            ComponentDispatcher.ThreadFilterMessage -= OnThreadFilterMessage;
            _inputGuard?.Stop();
            _inputGuard = null;
            _previewHostWatchTimer?.Stop();
            _previewHostWatchTimer = null;
            _statsTimer?.Stop();
            _statsTimer = null;

            MediaPlayer? mp;
            Media? media;
            lock (_playerLock)
            {
                mp = _mediaPlayer;
                media = _currentMedia;
                _mediaPlayer = null;
                _currentMedia = null;
            }

            if (mp is not null)
            {
                mp.Playing -= OnMediaPlaying;
                mp.EncounteredError -= OnMediaError;
                mp.EndReached -= OnMediaEndReached;
                PlayerView.MediaPlayer = null;
                // Stop/dispose on threadpool so UI close never blocks on LibVLC thread teardown.
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { mp.Stop(); } catch { }
                    try { mp.Dispose(); } catch { }
                    try { media?.Dispose(); } catch { }
                    VlcEngineService.UnregisterActivePlayer();
                });
            }

            if (_attached && _mode == PlaybackMode.DesktopWallpaper)
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                _desktopHost.DetachAndRestore(hwnd, _hostHandle, _activeHostMode);
                _attached = false;
            }

            try { PlayerView.Dispose(); } catch { }
            SetState(VideoPlaybackState.Stopped, "Window closed.");
            PlaybackStateChanged = null;
            MetadataLoaded = null;
        }
        catch (Exception ex)
        {
            AppLogger.Error("VideoEngine", "Cleanup error in PlaybackWindow.OnClosed.", ex);
        }

        base.OnClosed(e);
    }

    private Media CreateConfiguredMedia(LibVLC libVlc, string fullPath, AdaptiveEvaluation adaptive)
    {
        var media = new Media(libVlc, new Uri(fullPath, UriKind.Absolute));
        if (_mode != PlaybackMode.DesktopWallpaper || _settings.Loop)
        {
            media.AddOption(":input-repeat=65535");
        }
        foreach (var opt in MotionLockAdaptiveEngine.BuildLibVlcMediaOptions(adaptive))
        {
            media.AddOption(opt);
        }
        return media;
    }

    private void StartStatsMonitor()
    {
        _lastDecodedVideo = 0;
        _lastDisplayedPictures = 0;
        _decodedFpsWindows.Clear();
        _displayedFpsWindows.Clear();
        _lastStatsSampleUtc = DateTime.UtcNow;
        _statsTimer?.Stop();
        _statsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _statsTimer.Tick += (_, _) =>
        {
            if (_disposed || _currentMedia is null || CurrentState != VideoPlaybackState.Playing)
                return;

            try
            {
                var stats = _currentMedia.Statistics;
                var now = DateTime.UtcNow;
                double dt = (now - _lastStatsSampleUtc).TotalSeconds;
                long decoded = stats.DecodedVideo;
                long displayed = stats.DisplayedPictures;

                if (dt > 0.2)
                {
                    if (decoded > _lastDecodedVideo)
                    {
                        ObservedDecodedFps = (decoded - _lastDecodedVideo) / dt;
                        _decodedFpsWindows.Add(ObservedDecodedFps);
                    }
                    if (displayed > _lastDisplayedPictures)
                    {
                        ObservedFps = (displayed - _lastDisplayedPictures) / dt;
                        _displayedFpsWindows.Add(ObservedFps);
                    }
                }

                ObservedDecodedFrames = decoded;
                ObservedDisplayedFrames = displayed;
                ObservedDroppedFrames = stats.LostPictures;
                _lastDecodedVideo = decoded;
                _lastDisplayedPictures = displayed;
                _lastStatsSampleUtc = now;

                double avgInterval = ObservedFps > 0 ? 1000.0 / ObservedFps : 0;
                LastAdaptiveEvaluation = _adaptiveEngine.Evaluate(
                    _settings,
                    isPaused: false,
                    ObservedFps,
                    avgInterval,
                    ObservedDroppedFrames);
            }
            catch { }
        };
        _statsTimer.Start();
    }
}
