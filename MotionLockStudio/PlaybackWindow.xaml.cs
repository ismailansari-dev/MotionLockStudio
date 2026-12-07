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

    private AppSettings _settings;
    private DesktopHostMode _activeHostMode = DesktopHostMode.None;
    private IntPtr _hostHandle = IntPtr.Zero;
    private bool _attached;
    private bool _disposed;

    private MediaPlayer? _mediaPlayer;
    private Media? _currentMedia;
    private bool _isPhoto;
    private int _recoveryAttempts;
    private const int MaxRecoveryAttempts = 2;

    private Point _initialMouse;
    private bool _hasInitialMouse;
    private DispatcherTimer? _inputGuard;
    private DateTime _openedUtc;

    public VideoPlaybackState CurrentState { get; private set; } = VideoPlaybackState.Stopped;
    public DesktopHostMode ActiveHostMode => _activeHostMode;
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
        IntPtr previewParentHwnd = default)
    {
        InitializeComponent();
        _videoPath = videoPath;
        _mode = mode;
        _settings = settings ?? SettingsStore.Load();
        _desktopHost = desktopHost ?? new WorkerWDesktopHostService();
        _previewParentHwnd = previewParentHwnd;

        if (_mode == PlaybackMode.ScreensaverFull)
        {
            ShowActivated = true;
            Focusable = true;
            Topmost = true;
            WindowState = WindowState.Maximized;
            Cursor = Cursors.None;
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
        }

        Loaded += OnWindowLoaded;
        SizeChanged += (_, _) => ApplyVideoScaling();
        DpiChanged += (_, _) => UpdateDisplayBoundsAndScaling();
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        KeyDown += OnUserKeyDown;
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        _openedUtc = DateTime.UtcNow;

        if (_mode == PlaybackMode.ScreensaverFull)
        {
            try
            {
                _initialMouse = PointToScreen(Mouse.GetPosition(this));
                _hasInitialMouse = true;
            }
            catch
            {
                _hasInitialMouse = false;
            }

            _inputGuard = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _inputGuard.Tick += (_, _) => _inputGuard?.Stop();
            _inputGuard.Start();
            Focus();
        }
        else if (_mode == PlaybackMode.ScreensaverMiniPreview && _previewParentHwnd != IntPtr.Zero)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            _desktopHost.AttachToPreviewHost(hwnd, _previewParentHwnd);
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
            var libVlc = await Task.Run(() => VlcEngineService.GetOrCreate(_settings.HardwareAcceleration));
            if (_disposed) return;

            _mediaPlayer = new MediaPlayer(libVlc);
            VlcEngineService.RegisterActivePlayer();
            _mediaPlayer.Playing += OnMediaPlaying;
            _mediaPlayer.EncounteredError += OnMediaError;
            _mediaPlayer.EndReached += OnMediaEndReached;

            PlayerView.MediaPlayer = _mediaPlayer;

            _currentMedia = new Media(libVlc, new Uri(validation.NormalizedPath, UriKind.Absolute));
            if (_mode != PlaybackMode.DesktopWallpaper || _settings.Loop)
            {
                _currentMedia.AddOption(":input-repeat=65535");
            }

            ApplySettings(_settings);

            if (!_mediaPlayer.Play(_currentMedia))
            {
                ShowMediaError("LibVLC could not start playback for the selected video.");
                return;
            }

            SetState(VideoPlaybackState.Playing, $"Playing {validation.FileName}");
            AppLogger.Info("VideoEngine", $"Started LibVLC playback ({_mode}): {validation.FileName}");
        }
        catch (Exception ex)
        {
            AppLogger.Error("VideoEngine", "Failed to initialize LibVLC playback.", ex);
            ShowMediaError($"Unable to start video playback: {ex.Message}");
        }
    }

    private void OnMediaPlaying(object? sender, EventArgs e)
    {
        if (_mediaPlayer is null) return;
        uint w = 0, h = 0;
        _mediaPlayer.Size(0, ref w, ref h);
        var duration = _mediaPlayer.Length > 0 ? TimeSpan.FromMilliseconds(_mediaPlayer.Length) : TimeSpan.Zero;

        Dispatcher.BeginInvoke(() =>
        {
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
            _recoveryAttempts++;
            AppLogger.Warn("VideoEngine", $"Attempting playback recovery ({_recoveryAttempts}/{MaxRecoveryAttempts}) for '{Path.GetFileName(_videoPath)}'.");
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Thread.Sleep(350);
                if (_disposed || _mediaPlayer is null || _currentMedia is null) return;
                try
                {
                    _mediaPlayer.Stop();
                    if (_mediaPlayer.Play(_currentMedia))
                        Dispatcher.BeginInvoke(() => SetState(VideoPlaybackState.Playing, $"Recovered playback ({Path.GetFileName(_videoPath)})."));
                }
                catch { }
            });
            return;
        }

        Dispatcher.BeginInvoke(() => ShowMediaError(
            "LibVLC encountered an error decoding this video file.\n" +
            "Verify the file is not corrupted and is readable."));
    }

    public DesktopAttachResult AttachToDesktop()
    {
        if (_mode != PlaybackMode.DesktopWallpaper)
            return new DesktopAttachResult(false, DesktopHostMode.None, IntPtr.Zero, "Not in desktop wallpaper mode.");

        if (_attached)
            return new DesktopAttachResult(true, _activeHostMode, _hostHandle, "Already attached.");

        var hwnd = new WindowInteropHelper(this).Handle;
        var result = _desktopHost.Attach(hwnd, _settings.AllowDesktopFallback);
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
        bool effectiveMute = _mode == PlaybackMode.ScreensaverMiniPreview || _settings.Muted;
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

        var mute = _mode == PlaybackMode.ScreensaverMiniPreview || settings.Muted;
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

    public void PausePlayback()
    {
        if (_isPhoto)
        {
            SetState(VideoPlaybackState.Paused, "Photo wallpaper paused.");
            return;
        }
        if (_mediaPlayer is null || CurrentState != VideoPlaybackState.Playing) return;
        _mediaPlayer.SetPause(true);
        SetState(VideoPlaybackState.Paused, "Playback paused (CPU usage minimized).");
    }

    public void ResumePlayback()
    {
        if (_isPhoto)
        {
            SetState(VideoPlaybackState.Playing, $"Displaying {Path.GetFileName(_videoPath)}");
            return;
        }
        if (_mediaPlayer is null || _disposed) return;
        if (CurrentState == VideoPlaybackState.Paused)
        {
            _mediaPlayer.SetPause(false);
            SetState(VideoPlaybackState.Playing, "Playback resumed.");
        }
        else if (CurrentState == VideoPlaybackState.Stopped && _currentMedia is not null)
        {
            if (_mediaPlayer.Play(_currentMedia))
                SetState(VideoPlaybackState.Playing, "Playback resumed.");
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
        const int VK_ESCAPE = 0x1B;

        if (msg.message == WM_KEYDOWN)
        {
            if (msg.wParam.ToInt32() == VK_ESCAPE || _inputGuard?.IsEnabled != true)
            {
                handled = true;
                Close();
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

        Point current;
        try
        {
            current = PointToScreen(e.GetPosition(this));
        }
        catch
        {
            return;
        }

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

            var mp = _mediaPlayer;
            var media = _currentMedia;
            _mediaPlayer = null;
            _currentMedia = null;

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

            SetState(VideoPlaybackState.Stopped, "Window closed.");
        }
        catch (Exception ex)
        {
            AppLogger.Error("VideoEngine", "Cleanup error in PlaybackWindow.OnClosed.", ex);
        }

        base.OnClosed(e);
    }
}
