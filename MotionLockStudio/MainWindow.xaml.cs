using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using MotionLockStudio.Models;
using MotionLockStudio.Services;
using MotionLockStudio.Services.Experimental;

namespace MotionLockStudio;

public sealed class PlaylistSelectionItem
{
    public string Id { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public bool IsSelected { get; set; }
}

public partial class MainWindow : Window
{
    private AppSettings _settings;
    private List<MediaLibraryItem> _library;
    private List<WallpaperPlaylist> _playlists;
    private WallpaperPlaylist _activePlaylist;
    private IReadOnlyList<MonitorDisplayInfo> _monitors = Array.Empty<MonitorDisplayInfo>();
    private readonly WallpaperRotationService _rotationService = new();

    private PlaybackWindow? _desktopVideoWindow;
    private readonly Dictionary<string, PlaybackWindow> _perMonitorWindows = new(StringComparer.OrdinalIgnoreCase);
    private PlaybackWindow? _testSaverWindow;
    private CancellationTokenSource? _benchCts;
    private BenchmarkRunReport? _lastBenchReport;
    private Point _dragStartPoint;
    private PlaylistSelectionItem? _draggedPlaylistItem;

    private string? _selectedLockSourcePath;
    private string? _preparedLockJpgPath;
    private string? _selectedDesktopPath;
    private string? _selectedSaverPath;
    private MediaFilter _libraryFilter = MediaFilter.All;
    private bool _isInitializing = true;

    public bool IsDesktopPlaybackActive => _desktopVideoWindow is not null;
    public bool IsTestScreensaverActive => _testSaverWindow is not null;
    public bool IsRotationActive => _rotationService.State != RotationState.Stopped;

    public MainWindow(string initialTab = "Home")
    {
        InitializeComponent();
        _settings = SettingsStore.Load();
        _library = MediaLibraryService.Load(_settings);
        _playlists = PlaylistService.Load(_settings);
        _activePlaylist = _playlists.FirstOrDefault(p => p.Id == _settings.ActivePlaylistId) ?? _playlists[0];
        _settings.ActivePlaylistId = _activePlaylist.Id;

        _selectedDesktopPath = !string.IsNullOrWhiteSpace(_settings.DesktopWallpaperPath)
            ? _settings.DesktopWallpaperPath
            : _settings.VideoPath;
        _selectedLockSourcePath = _settings.LockScreenImagePath;
        _selectedSaverPath = !string.IsNullOrWhiteSpace(_settings.ScreensaverMediaPath)
            ? _settings.ScreensaverMediaPath
            : _settings.VideoPath;

        _rotationService.StatusChanged += OnRotationStatusChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        ApplySettingsToUi();
        SelectTab(initialTab);
        RefreshAllViews();

        _isInitializing = false;

        if (_settings.AutoResumeRotationOnStartup && _settings.RotationEnabled)
            Dispatcher.BeginInvoke(() => TryStartRotationFromSettings(silent: true));
    }

    public void SelectTab(string tabName)
    {
        RadioButton target = tabName switch
        {
            "LockScreen" => NavLockScreen,
            "Desktop" => NavDesktop,
            "Screensaver" => NavScreensaver,
            "Library" => NavLibrary,
            "Benchmark" => NavBenchmark,
            "Settings" => NavSettings,
            _ => NavHome
        };
        target.IsChecked = true;
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton rb || rb.Tag is not string tag) return;

        ViewHome.Visibility = tag == "Home" ? Visibility.Visible : Visibility.Collapsed;
        ViewLockScreen.Visibility = tag == "LockScreen" ? Visibility.Visible : Visibility.Collapsed;
        ViewDesktop.Visibility = tag == "Desktop" ? Visibility.Visible : Visibility.Collapsed;
        ViewScreensaver.Visibility = tag == "Screensaver" ? Visibility.Visible : Visibility.Collapsed;
        ViewLibrary.Visibility = tag == "Library" ? Visibility.Visible : Visibility.Collapsed;
        ViewBenchmark.Visibility = tag == "Benchmark" ? Visibility.Visible : Visibility.Collapsed;
        ViewSettings.Visibility = tag == "Settings" ? Visibility.Visible : Visibility.Collapsed;

        // Navigation only refreshes static UI previews; it NEVER triggers playback.
        if (IsLoaded)
        {
            if (tag == "Home") RefreshHomePreviews();
            else if (tag == "Desktop") RefreshDesktopPreview();
            else if (tag == "Screensaver") RefreshScreensaverPreview();
            else if (tag == "Benchmark") RefreshBenchmarkDiagnostics();
        }
    }

    private void ApplySettingsToUi()
    {
        _isInitializing = true;

        SelectComboByTag(ThemeCombo, _settings.ThemeMode);
        SelectComboByTag(StretchCombo, _settings.VideoStretchMode);
        StartWithWindowsCheck.IsChecked = StartupService.IsEnabled();
        HardwareAccelCheck.IsChecked = _settings.HardwareAcceleration;
        AllowFallbackCheck.IsChecked = _settings.AllowDesktopFallback;
        SettingsStorageText.Text = MediaLibraryService.LibraryFolder;
        OnboardingCard.Visibility = _settings.HasCompletedOnboarding ? Visibility.Collapsed : Visibility.Visible;

        DesktopVolumeSlider.Value = Math.Clamp(_settings.DesktopVolume, 0, 100);
        DesktopMuteBtn.Content = _settings.Muted ? "Muted" : "Audio On";
        SelectComboByTag(DesktopMonitorModeCombo, _settings.DesktopMonitorMode);
        RefreshMonitorsUi();

        AutoResumeRotationCheck.IsChecked = _settings.AutoResumeRotationOnStartup;
        // Rotation is never auto-started unless AutoResumeRotationOnStartup is explicitly enabled.
        RotationEnabledCheck.IsChecked = _settings.AutoResumeRotationOnStartup && _settings.RotationEnabled;
        RefreshExperimentalLockGateUi();
        LockCapabilityText.Text = WindowsLockScreenService.GetCapabilityReport().Summary;

        PlaylistCombo.ItemsSource = null;
        PlaylistCombo.ItemsSource = _playlists;
        PlaylistCombo.SelectedItem = _activePlaylist;
        SyncPlaylistSettingsToUi();

        _isInitializing = false;
    }

    private static void SelectComboByTag(ComboBox combo, string tag)
    {
        foreach (ComboBoxItem item in combo.Items)
        {
            if (string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
        if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    private void RefreshAllViews()
    {
        RefreshLibraryLists();
        RefreshHomePreviews();
        RefreshLockPreview();
        RefreshDesktopPreview();
        RefreshScreensaverPreview();
        RefreshRotationPlaylist();
    }

    private void RefreshLibraryLists()
    {
        var query = LibrarySearchBox?.Text;
        LibraryGrid.ItemsSource = MediaLibraryService.Query(_library, query, _libraryFilter);

        var available = _library.Where(i => i.IsAvailable).ToList();
        HomeRecentList.ItemsSource = available.Take(8).ToList();
        LockLibraryList.ItemsSource = available;
        DesktopLibraryList.ItemsSource = available;
        SaverLibraryList.ItemsSource = available;
    }

    private void RefreshRotationPlaylist()
    {
        var byId = _library.ToDictionary(i => i.Id, StringComparer.Ordinal);
        var items = new List<PlaylistSelectionItem>();
        foreach (var id in _activePlaylist.ItemIds)
        {
            if (byId.TryGetValue(id, out var item))
            {
                items.Add(new PlaylistSelectionItem
                {
                    Id = item.Id,
                    FileName = item.IsAvailable
                        ? $"{item.FileName} ({item.MediaTypeLabel})"
                        : $"{item.FileName} (Missing)",
                    IsSelected = true
                });
            }
        }
        foreach (var item in _library.Where(i => i.IsAvailable && !_activePlaylist.ItemIds.Contains(i.Id)))
        {
            items.Add(new PlaylistSelectionItem
            {
                Id = item.Id,
                FileName = $"{item.FileName} ({item.MediaTypeLabel})",
                IsSelected = false
            });
        }
        RotationPlaylistBox.ItemsSource = items;
        DeletePlaylistBtn.IsEnabled = _playlists.Count > 1;
    }

    private void SyncPlaylistSettingsToUi()
    {
        SelectComboByTag(RotationOrderCombo, _activePlaylist.Order);
        var intervalTag = _activePlaylist.IntervalMinutes is 10 or 15 or 20 or 30 or 60
            ? _activePlaylist.IntervalMinutes.ToString()
            : "Custom";
        SelectComboByTag(RotationIntervalCombo, intervalTag);
        CustomIntervalPanel.Visibility = intervalTag == "Custom" ? Visibility.Visible : Visibility.Collapsed;
        CustomIntervalBox.Text = _activePlaylist.IntervalMinutes.ToString();
    }

    // ==================== ONBOARDING ====================

    private void DismissOnboarding_Click(object sender, RoutedEventArgs e)
    {
        _settings.HasCompletedOnboarding = true;
        SettingsStore.Save(_settings);
        OnboardingCard.Visibility = Visibility.Collapsed;
        SetStatus("First-run guide dismissed. You can re-open it anytime in Settings.");
    }

    private void ShowOnboarding_Click(object sender, RoutedEventArgs e)
    {
        OnboardingCard.Visibility = Visibility.Visible;
        SelectTab("Home");
    }

    // ==================== HOME ====================

    private void RefreshHomePreviews()
    {
        if (!string.IsNullOrWhiteSpace(_selectedDesktopPath) && File.Exists(_selectedDesktopPath))
        {
            HomeDesktopName.Text = Path.GetFileName(_selectedDesktopPath);
            HomeDesktopStatus.Text = _desktopVideoWindow is not null ? "Running" : "Ready (Stopped)";
            ShowStaticThumbnail(_selectedDesktopPath, HomeDesktopImage, HomeDesktopEmpty);
        }
        else
        {
            HomeDesktopImage.Source = null;
            HomeDesktopImage.Visibility = Visibility.Collapsed;
            HomeDesktopEmpty.Visibility = Visibility.Visible;
            HomeDesktopName.Text = "—";
            HomeDesktopStatus.Text = "Idle";
        }

        var lockImg = !string.IsNullOrWhiteSpace(_settings.LockScreenImagePath) && File.Exists(_settings.LockScreenImagePath)
            ? _settings.LockScreenImagePath
            : File.Exists(LockScreenFrameService.DefaultExportPath) ? LockScreenFrameService.DefaultExportPath : null;

        if (lockImg is not null)
        {
            HomeLockImage.Source = LoadBitmapNoLock(lockImg);
            HomeLockEmpty.Visibility = Visibility.Collapsed;
            HomeLockName.Text = Path.GetFileName(lockImg);
            HomeLockStatus.Text = "Configured";
        }
        else
        {
            HomeLockImage.Source = null;
            HomeLockEmpty.Visibility = Visibility.Visible;
            HomeLockName.Text = "—";
            HomeLockStatus.Text = "Not configured";
        }

        if (!string.IsNullOrWhiteSpace(_selectedSaverPath) && File.Exists(_selectedSaverPath))
            HomeSaverStatus.Text = $"Ready: {Path.GetFileName(_selectedSaverPath)}";
        else
            HomeSaverStatus.Text = "No screensaver media selected.";
    }

    private void HomeRecentList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HomeRecentList.SelectedItem is not MediaLibraryItem item || !item.IsAvailable) return;
        _selectedDesktopPath = item.FilePath;
        _settings.DesktopWallpaperPath = item.FilePath;
        SettingsStore.Save(_settings);
        SelectTab("Desktop");
    }

    // ==================== IMPORT ====================

    private async void ImportAny_Click(object sender, RoutedEventArgs e)
    {
        await ImportWithFilterAsync(
            "Media files|*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.mp4;*.m4v;*.mov;*.wmv;*.avi;*.mkv;*.webm|All files|*.*",
            "Import Wallpapers (Photos & Videos)");
    }

    private async void ImportPhotos_Click(object sender, RoutedEventArgs e)
    {
        await ImportWithFilterAsync(
            "Image files|*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.tif;*.tiff|All files|*.*",
            "Import Photos");
    }

    private async void ImportVideos_Click(object sender, RoutedEventArgs e)
    {
        await ImportWithFilterAsync(
            "Video files|*.mp4;*.m4v;*.mov;*.wmv;*.avi;*.mpg;*.mpeg;*.mkv;*.webm|All files|*.*",
            "Import Videos");
    }

    private async Task ImportWithFilterAsync(string filter, string title)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = filter,
            Multiselect = true,
            CheckFileExists = true
        };

        if (dialog.ShowDialog() != true || dialog.FileNames.Length == 0) return;

        SetStatus($"Importing {dialog.FileNames.Length} item(s)...");
        System.Windows.Input.Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
        MediaImportResult importResult;
        try
        {
            importResult = await MediaLibraryService.ImportFilesDetailedAsync(_library, dialog.FileNames);
        }
        finally
        {
            System.Windows.Input.Mouse.OverrideCursor = null;
        }

        var added = importResult.Added;
        if (added.Count > 0)
        {
            var first = added[0];
            if (string.IsNullOrWhiteSpace(_selectedDesktopPath))
                _selectedDesktopPath = first.FilePath;
            if (string.IsNullOrWhiteSpace(_selectedSaverPath))
                _selectedSaverPath = first.FilePath;
            if (first.MediaType == MediaKind.Photo && string.IsNullOrWhiteSpace(_selectedLockSourcePath))
                _selectedLockSourcePath = first.FilePath;
        }

        RefreshAllViews();
        var notes = new List<string>();
        if (added.Count > 0)
            notes.Add($"Imported {added.Count} item(s)");
        if (importResult.SkippedDuplicates > 0)
            notes.Add($"{importResult.SkippedDuplicates} duplicate(s) skipped");
        if (importResult.SkippedUnsupportedOrMissing > 0)
            notes.Add($"{importResult.SkippedUnsupportedOrMissing} unsupported/missing file(s) skipped");

        SetStatus(
            notes.Count > 0 ? string.Join(" • ", notes) + "." : "No new items were imported.",
            isError: added.Count == 0 && importResult.SkippedUnsupportedOrMissing > 0);
    }

    // ==================== LOCK SCREEN ====================

    private void LockLibraryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LockLibraryList.SelectedItem is not MediaLibraryItem item || !item.IsAvailable) return;
        SelectForLockScreen(item);
    }

    private void SelectForLockScreen(MediaLibraryItem item)
    {
        _selectedLockSourcePath = item.FilePath;
        if (item.MediaType == MediaKind.Video)
        {
            // Never auto-extract or start LibVLC on selection; wait for explicit Extract Frame click.
            LockVideoFrameControls.Visibility = Visibility.Visible;
            ShowStaticThumbnail(item.FilePath, LockFramePreviewImage, LockFramePreviewEmpty);
            LockPreviewAspectLabel.Text = "Click 'Extract Frame' to capture Smart Fill JPG";
            ApplyLockScreenBtn.IsEnabled = false;
            LockApplyStatusText.Text = "Choose a timestamp on the slider and click 'Extract Frame'.";
        }
        else
        {
            LockVideoFrameControls.Visibility = Visibility.Collapsed;
            PrepareLockPhotoPreview(item.FilePath);
        }
    }

    private void PrepareLockPhotoPreview(string photoPath)
    {
        try
        {
            int targetW = Math.Max(640, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN));
            int targetH = Math.Max(480, NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN));
            var staged = LockScreenFrameService.DefaultExportPath;
            StaticWallpaperService.PreparePhotoForDisplay(photoPath, staged, targetW, targetH, VideoScalingMode.SmartFill);

            _preparedLockJpgPath = staged;
            LockFramePreviewImage.Source = LoadBitmapNoLock(staged);
            LockFramePreviewImage.Visibility = Visibility.Visible;
            LockFramePreviewEmpty.Visibility = Visibility.Collapsed;
            LockPreviewAspectLabel.Text = $"Smart Fill ({targetW}×{targetH})";
            ApplyLockScreenBtn.IsEnabled = true;
            LockApplyStatusText.Text = "Ready to set as Lock Screen.";
        }
        catch (Exception ex)
        {
            SetStatus($"Unable to preview photo: {ex.Message}", isError: true);
        }
    }

    private async Task ExtractLockFrameFromVideoAsync(string videoPath, TimeSpan ts)
    {
        CaptureFrameBtn.IsEnabled = false;
        ApplyLockScreenBtn.IsEnabled = false;
        SetStatus($"Extracting Smart Fill frame at {ts:mm\\:ss}...");

        try
        {
            int targetW = Math.Max(640, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN));
            int targetH = Math.Max(480, NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN));
            var frame = await LockScreenFrameService.ExtractFrameAsync(
                videoPath, ts, targetW, targetH, LockScreenFrameService.DefaultExportPath);

            _preparedLockJpgPath = frame.FilePath;
            LockFramePreviewImage.Source = LoadBitmapNoLock(frame.FilePath);
            LockFramePreviewImage.Visibility = Visibility.Visible;
            LockFramePreviewEmpty.Visibility = Visibility.Collapsed;
            LockPreviewAspectLabel.Text = $"Smart Fill ({frame.Width}×{frame.Height})";
            ApplyLockScreenBtn.IsEnabled = true;
            LockApplyStatusText.Text = $"Extracted frame at {frame.FormattedTime}. Click 'Set Lock Screen' to apply.";
            SetStatus($"Extracted Smart Fill frame ({frame.Width}×{frame.Height}).");
        }
        catch (Exception ex)
        {
            AppLogger.Error("LockScreenFrame", "Frame extraction failed.", ex);
            SetStatus($"Frame extraction failed: {ex.Message}", isError: true);
        }
        finally
        {
            CaptureFrameBtn.IsEnabled = true;
        }
    }

    private void RefreshLockPreview()
    {
        if (!string.IsNullOrWhiteSpace(_preparedLockJpgPath) && File.Exists(_preparedLockJpgPath))
        {
            LockFramePreviewImage.Source = LoadBitmapNoLock(_preparedLockJpgPath);
            LockFramePreviewImage.Visibility = Visibility.Visible;
            LockFramePreviewEmpty.Visibility = Visibility.Collapsed;
            ApplyLockScreenBtn.IsEnabled = true;
        }
    }

    private void LockTimelineSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LockTimelineTimeText is null) return;
        LockTimelineTimeText.Text = TimeSpan.FromSeconds(e.NewValue).ToString(@"mm\:ss");
    }

    private async void CaptureFrameAtTime_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedLockSourcePath) || !MediaLibraryService.IsVideoFile(_selectedLockSourcePath))
            return;

        await ExtractLockFrameFromVideoAsync(_selectedLockSourcePath, TimeSpan.FromSeconds(LockTimelineSlider.Value));
    }

    private async void ApplyLockScreen_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_preparedLockJpgPath) || !File.Exists(_preparedLockJpgPath))
            return;

        ApplyLockScreenBtn.IsEnabled = false;
        try
        {
            var result = await WindowsLockScreenService.ApplyOrExportAsync(
                _preparedLockJpgPath,
                LockScreenFrameService.DefaultExportPath,
                openSettingsIfManual: true);

            if (result.Status != LockScreenApplyStatus.Failed)
            {
                _settings.LockScreenImagePath = result.ImagePath;
                SettingsStore.Save(_settings);
                RefreshHomePreviews();
            }

            LockApplyStatusText.Text = result.Message;
            LockCapabilityText.Text = WindowsLockScreenService.GetCapabilityReport().Summary;
            SetStatus(result.Message, isError: result.Status == LockScreenApplyStatus.Failed);
            MessageBox.Show(result.Message, "MotionLock Studio", MessageBoxButton.OK,
                result.Status == LockScreenApplyStatus.Failed ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
        finally
        {
            ApplyLockScreenBtn.IsEnabled = true;
        }
    }

    private void OpenLockScreenSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!SystemSettingsLauncher.OpenLockScreenSettings(out var err))
            MessageBox.Show($"Could not open Windows Lock Screen Settings: {err}", "MotionLock Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void RefreshExperimentalLockGateUi()
    {
        var report = ExperimentalLockScreenGateService.EvaluateCompatibility(_settings);
        ExperimentalLockEnableCheck.IsChecked = false;
        ExperimentalLockStatusBadge.Text = report.CanActivate ? "Ready" : "Disabled (Gated)";
        ExperimentalLockDetailText.Text = report.Summary;
    }

    private void ExperimentalLockEnable_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        if (ExperimentalLockEnableCheck.IsChecked == true)
        {
            var report = ExperimentalLockScreenGateService.EvaluateCompatibility(_settings);
            if (!report.CanActivate)
            {
                _isInitializing = true;
                ExperimentalLockEnableCheck.IsChecked = false;
                _isInitializing = false;
                ExperimentalLockDetailText.Text = report.Summary;
                SetStatus("Experimental Video Lock Screen remains disabled for safety.", isError: false);
                MessageBox.Show(report.Summary, "MotionLock Studio — Compatibility Gate",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
    }

    private void RestoreNativeLockScreen_Click(object sender, RoutedEventArgs e)
    {
        ExperimentalLockScreenGateService.DisableAndRestoreNative(_settings);
        RefreshExperimentalLockGateUi();
        SetStatus("Native Windows Lock Screen behavior preserved.");
    }

    private void OpenRendererHarness_Click(object sender, RoutedEventArgs e)
    {
        var sourcePath = _selectedLockSourcePath ?? _selectedDesktopPath ?? _settings.VideoPath;
        var harness = new Views.RendererHarnessWindow(sourcePath);
        harness.Show();
    }

    private async void RestorePreviousLock_Click(object sender, RoutedEventArgs e)
    {
        var result = await WindowsLockScreenService.RestorePreviousLockScreenAsync(openSettingsIfManual: true);
        LockApplyStatusText.Text = result.Message;
        LockCapabilityText.Text = WindowsLockScreenService.GetCapabilityReport().Summary;
        SetStatus(result.Message, isError: result.Status == LockScreenApplyStatus.Failed);
        MessageBox.Show(result.Message, "MotionLock Studio", MessageBoxButton.OK,
            result.Status == LockScreenApplyStatus.Failed ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }

    // ==================== PERFORMANCE BENCHMARK ====================

    private void RefreshBenchmarkDiagnostics()
    {
        var diag = DisplayCapabilityDiagnostics.Inspect();
        BenchDiagText.Text = diag.Summary;
        RunBenchBtn.IsEnabled = diag.CanRunInAppBenchmark && _benchCts is null;
    }

    private async void RunBenchmark_Click(object sender, RoutedEventArgs e)
    {
        var sourcePath = _selectedDesktopPath ?? _settings.VideoPath;
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            MessageBox.Show("Select a video in Desktop Wallpaper or My Library first.", "MotionLock Studio",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var diag = DisplayCapabilityDiagnostics.Inspect();
        var profileTag = (BenchProfileCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        var profile = profileTag switch
        {
            "1080p" => LockScreenRenderProfile.Profile1080p,
            "4K" => LockScreenRenderProfile.Profile4K,
            _ => LockScreenRenderProfile.Profile720p
        };

        bool swMode = ((BenchRenderCombo.SelectedItem as ComboBoxItem)?.Tag as string) == "SW";
        var prevRenderMode = RenderOptions.ProcessRenderMode;
        RenderOptions.ProcessRenderMode = swMode ? RenderMode.SoftwareOnly : RenderMode.Default;

        RunBenchBtn.IsEnabled = false;
        CancelBenchBtn.IsEnabled = true;
        ExportBenchJsonBtn.IsEnabled = false;
        ExportBenchCsvBtn.IsEnabled = false;
        _benchCts = new CancellationTokenSource();
        var ct = _benchCts.Token;

        try
        {
            var cacheDir = Path.Combine(SettingsStore.SettingsFolder, "cache");
            var cacheFile = Path.Combine(cacheDir, $"{Path.GetFileNameWithoutExtension(sourcePath)}_{profile}_h264_cache.mp4");
            if (!File.Exists(cacheFile))
            {
                BenchResultText.Text = $"Pre-generating {profile} H.264 cache...";
                bool ok = await ExperimentalLockScreenGateService.PrepareCompatibleH264CacheAsync(sourcePath, cacheFile, profile, ct);
                if (!ok)
                {
                    BenchResultText.Text = "Failed to prepare H.264 cache.";
                    return;
                }
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            var target = new WpfWriteableBitmapXamlTarget(BenchPreviewImage);
            var frameSource = new NativeMediaFoundationFrameSource();
            var benchSettings = new AppSettings { ExperimentalLockVideoPath = cacheFile };
            using var ctrl = new ExperimentalLockScreenSessionController(benchSettings, frameSource, target);
            var cfg = new LockScreenRendererConfig(cacheFile, profile, HardwareDecode: !swMode, Muted: true, Loop: true, DimPercent: 0);

            if (!ctrl.StartPacedBackgroundLoop(Dispatcher, cfg, maxFps: 30))
            {
                BenchResultText.Text = ctrl.LastStatus;
                return;
            }

            BenchResultText.Text = "Warming up (5s)...";
            await Task.Delay(TimeSpan.FromSeconds(5), ct);

            var proc = Process.GetCurrentProcess();
            proc.Refresh();
            double cpuStart = proc.TotalProcessorTime.TotalSeconds;

            for (int sec = 1; sec <= 60; sec++)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
                var snap = ctrl.GetMetricsSnapshot();
                BenchResultText.Text = $"Measuring {sec}/60s | FPS: {snap.PresentedFps:0.0} | Decoded: {snap.DecodedFrames} | Dropped: {snap.DroppedFrames}";
            }

            proc.Refresh();
            double cpuDelta = proc.TotalProcessorTime.TotalSeconds - cpuStart;
            double ramMb = proc.WorkingSet64 / (1024.0 * 1024.0);
            var finalMetrics = ctrl.GetMetricsSnapshot();

            _lastBenchReport = new BenchmarkRunReport(
                DateTimeOffset.UtcNow,
                profile.ToString(),
                swMode,
                diag.IsPhysicalInteractiveSession,
                diag.IsPhysicalInteractiveSession ? "PhysicalInteractiveVerified" : "NonPhysicalSession_Inconclusive",
                $"{diag.WindowStationName}\\{diag.DesktopName} (Session {diag.SessionId})",
                diag.DisplayAdapterName,
                5,
                60,
                finalMetrics.DecodedFrames,
                finalMetrics.DecoderThroughputFps,
                finalMetrics.PresentedFrames,
                finalMetrics.PresentedFps,
                finalMetrics.DroppedFrames,
                finalMetrics.AvgFrameIntervalMs,
                finalMetrics.P95FrameIntervalMs,
                finalMetrics.MaxFrameIntervalMs,
                finalMetrics.AvgDecodeMs,
                cpuDelta,
                ramMb);

            ExportBenchJsonBtn.IsEnabled = true;
            ExportBenchCsvBtn.IsEnabled = true;
            BenchResultText.Text =
                $"Completed ({_lastBenchReport.VerificationStatus}) | " +
                $"FPS: {_lastBenchReport.PresentedFps:0.0} | Decoded: {_lastBenchReport.DecodedFrames} ({_lastBenchReport.DecoderThroughputFps:0.0}/s, {_lastBenchReport.AvgDecodeMs:0.0}ms) | " +
                $"Dropped: {_lastBenchReport.DroppedFrames} | Interval(avg/p95/max): {_lastBenchReport.AvgFrameIntervalMs:0.0}/{_lastBenchReport.P95FrameIntervalMs:0.0}/{_lastBenchReport.MaxFrameIntervalMs:0.0}ms | " +
                $"CPU: {cpuDelta:0.0}s | RAM: {ramMb:0.0} MB";
        }
        catch (OperationCanceledException)
        {
            BenchResultText.Text = "Benchmark cancelled.";
        }
        finally
        {
            RenderOptions.ProcessRenderMode = prevRenderMode;
            _benchCts?.Dispose();
            _benchCts = null;
            CancelBenchBtn.IsEnabled = false;
            RefreshBenchmarkDiagnostics();
        }
    }

    private void CancelBenchmark_Click(object sender, RoutedEventArgs e) => _benchCts?.Cancel();

    private void ExportBenchJson_Click(object sender, RoutedEventArgs e)
    {
        if (_lastBenchReport is null) return;
        var path = BenchmarkReportService.ExportJson(_lastBenchReport);
        SetStatus($"Exported JSON benchmark report to {path}");
    }

    private void ExportBenchCsv_Click(object sender, RoutedEventArgs e)
    {
        if (_lastBenchReport is null) return;
        var path = BenchmarkReportService.ExportCsv(_lastBenchReport);
        SetStatus($"Exported CSV benchmark report to {path}");
    }

    // ==================== DESKTOP WALLPAPER & ROTATION ====================

    private void DesktopLibraryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DesktopLibraryList.SelectedItem is not MediaLibraryItem item || !item.IsAvailable) return;
        _selectedDesktopPath = item.FilePath;
        RefreshDesktopPreview();
    }

    private void RefreshDesktopPreview()
    {
        if (!string.IsNullOrWhiteSpace(_selectedDesktopPath) && File.Exists(_selectedDesktopPath))
        {
            DesktopSelectedLabel.Text = Path.GetFileName(_selectedDesktopPath);
            ShowStaticThumbnail(_selectedDesktopPath, DesktopPreviewImage, DesktopPreviewEmpty);
            var libItem = _library.FirstOrDefault(i => string.Equals(i.FilePath, _selectedDesktopPath, StringComparison.OrdinalIgnoreCase));
            DesktopMediaInfoText.Text = libItem is not null
                ? $"{libItem.MediaTypeLabel} • {libItem.Resolution} • {libItem.FileSizeText}"
                : Path.GetFileName(_selectedDesktopPath);
        }
        else
        {
            DesktopPreviewImage.Source = null;
            DesktopPreviewImage.Visibility = Visibility.Collapsed;
            DesktopPreviewEmpty.Visibility = Visibility.Visible;
            DesktopSelectedLabel.Text = "Preview";
            DesktopMediaInfoText.Text = "No active desktop playback.";
        }
    }

    private void RefreshMonitorsUi()
    {
        _monitors = MonitorManagerService.GetMonitors();
        bool isPerMonitor = string.Equals(_settings.DesktopMonitorMode, "PerMonitor", StringComparison.OrdinalIgnoreCase);
        PerMonitorTargetPanel.Visibility = isPerMonitor ? Visibility.Visible : Visibility.Collapsed;
        PerMonitorStretchPanel.Visibility = isPerMonitor ? Visibility.Visible : Visibility.Collapsed;

        DesktopMonitorTargetCombo.ItemsSource = _monitors;
        if (_monitors.Count > 0 && DesktopMonitorTargetCombo.SelectedIndex < 0)
            DesktopMonitorTargetCombo.SelectedIndex = 0;

        MonitorSummaryText.Text = $"Detected {_monitors.Count} display(s): " +
            string.Join(" | ", _monitors.Select(m => m.DisplayLabel));
    }

    private void IdentifyMonitors_Click(object sender, RoutedEventArgs e)
    {
        RefreshMonitorsUi();
        SetStatus(MonitorSummaryText.Text);
        MessageBox.Show(
            string.Join("\n", _monitors.Select(m => $"{m.DisplayLabel} at ({m.X}, {m.Y}) [{m.DeviceName}]")),
            "MotionLock Studio — Detected Displays",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private void DesktopMonitorMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (DesktopMonitorModeCombo.SelectedItem is ComboBoxItem item && item.Tag is string mode)
        {
            _settings.DesktopMonitorMode = mode;
            SettingsStore.Save(_settings);
            RefreshMonitorsUi();
            SetStatus($"Display mode set to {mode}.");
        }
    }

    private void DesktopMonitorTarget_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || DesktopMonitorTargetCombo.SelectedItem is not MonitorDisplayInfo mon) return;
        var cfg = _settings.MonitorConfigs.FirstOrDefault(c => string.Equals(c.DeviceName, mon.DeviceName, StringComparison.OrdinalIgnoreCase));
        _isInitializing = true;
        SelectComboByTag(DesktopMonitorStretchCombo, cfg?.StretchMode ?? _settings.VideoStretchMode);
        _isInitializing = false;
        if (!string.IsNullOrWhiteSpace(cfg?.MediaPath) && File.Exists(cfg.MediaPath))
        {
            _selectedDesktopPath = cfg.MediaPath;
            RefreshDesktopPreview();
        }
    }

    private void DesktopMonitorStretch_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || DesktopMonitorTargetCombo.SelectedItem is not MonitorDisplayInfo mon) return;
        if (DesktopMonitorStretchCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string stretch) return;

        var cfg = _settings.MonitorConfigs.FirstOrDefault(c => string.Equals(c.DeviceName, mon.DeviceName, StringComparison.OrdinalIgnoreCase));
        if (cfg is null)
        {
            cfg = new MonitorWallpaperConfig { DeviceName = mon.DeviceName, MediaPath = _selectedDesktopPath, StretchMode = stretch };
            _settings.MonitorConfigs.Add(cfg);
        }
        else
        {
            cfg.StretchMode = stretch;
        }
        SettingsStore.Save(_settings);
        if (_perMonitorWindows.TryGetValue(mon.DeviceName, out var win))
        {
            var perSettings = CloneSettingsWithStretch(_settings, stretch);
            win.ApplySettings(perSettings);
        }
        SetStatus($"{mon.DisplayLabel} scaling set to {stretch}.");
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            RefreshMonitorsUi();
            if (_perMonitorWindows.Count > 0)
            {
                var activeDevices = new HashSet<string>(_monitors.Select(m => m.DeviceName), StringComparer.OrdinalIgnoreCase);
                foreach (var kv in _perMonitorWindows.Where(k => !activeDevices.Contains(k.Key)).ToList())
                {
                    kv.Value.Close();
                    _perMonitorWindows.Remove(kv.Key);
                }
                SetStatus("Display configuration changed; updated active monitor wallpapers.");
            }
        });
    }

    private void SetDesktopWallpaper_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedDesktopPath) || !File.Exists(_selectedDesktopPath))
        {
            MessageBox.Show("Select a photo or video from My Library first.", "MotionLock Studio",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (string.Equals(_settings.DesktopMonitorMode, "PerMonitor", StringComparison.OrdinalIgnoreCase) &&
            DesktopMonitorTargetCombo.SelectedItem is MonitorDisplayInfo mon)
        {
            var stretch = (DesktopMonitorStretchCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? _settings.VideoStretchMode;
            var cfg = _settings.MonitorConfigs.FirstOrDefault(c => string.Equals(c.DeviceName, mon.DeviceName, StringComparison.OrdinalIgnoreCase));
            if (cfg is null)
            {
                cfg = new MonitorWallpaperConfig { DeviceName = mon.DeviceName, MediaPath = _selectedDesktopPath, StretchMode = stretch };
                _settings.MonitorConfigs.Add(cfg);
            }
            else
            {
                cfg.MediaPath = _selectedDesktopPath;
                cfg.StretchMode = stretch;
            }
            SettingsStore.Save(_settings);
            StartPerMonitorVideoWindow(mon, _selectedDesktopPath, stretch);
            return;
        }

        ApplyDesktopMedia(_selectedDesktopPath);
    }

    private void DesktopMute_Click(object sender, RoutedEventArgs e)
    {
        _settings.Muted = !_settings.Muted;
        SettingsStore.Save(_settings);
        DesktopMuteBtn.Content = _settings.Muted ? "Muted" : "Audio On";
        _desktopVideoWindow?.SetMuted(_settings.Muted);
        foreach (var w in _perMonitorWindows.Values)
            w.SetMuted(_settings.Muted);
        SetStatus(_settings.Muted ? "Desktop wallpaper audio muted." : "Desktop wallpaper audio unmuted.");
    }

    private void DesktopVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializing) return;
        int vol = (int)Math.Round(e.NewValue);
        _settings.DesktopVolume = vol;
        SettingsStore.Save(_settings);
        _desktopVideoWindow?.SetVolume(vol);
        foreach (var w in _perMonitorWindows.Values)
            w.SetVolume(vol);
    }

    private static AppSettings CloneSettingsWithStretch(AppSettings src, string stretch) => new()
    {
        Muted = src.Muted,
        DesktopVolume = src.DesktopVolume,
        Loop = src.Loop,
        AllowDesktopFallback = src.AllowDesktopFallback,
        VideoStretchMode = stretch,
        HardwareAcceleration = src.HardwareAcceleration,
        DesktopMonitorMode = src.DesktopMonitorMode
    };

    public void ApplyDesktopMedia(string path)
    {
        _settings.DesktopWallpaperPath = path;
        if (MediaLibraryService.IsVideoFile(path))
            _settings.VideoPath = path;
        SettingsStore.Save(_settings);

        if (MediaLibraryService.IsPhotoFile(path))
        {
            StopDesktopVideoWindow();
            var mode = VideoScalingService.ParseMode(_settings.VideoStretchMode);
            if (StaticWallpaperService.ApplyPhotoWallpaper(path, mode, out var msg))
                SetStatus(msg);
            else
                SetStatus(msg, isError: true);
        }
        else
        {
            StartDesktopVideoWindow(path);
        }

        RefreshHomePreviews();
    }

    private void StartDesktopVideoWindow(string videoPath)
    {
        try
        {
            StopDesktopVideoWindow();
            _settings.Loop = true;

            _desktopVideoWindow = new PlaybackWindow(videoPath, PlaybackMode.DesktopWallpaper, _settings);
            _desktopVideoWindow.PlaybackStateChanged += (state, msg) =>
            {
                Dispatcher.BeginInvoke(() => DesktopPlaybackStatusText.Text = $"Status: {state} — {msg}");
            };
            _desktopVideoWindow.MetadataLoaded += (w, h, dur) =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (w > 0 && h > 0)
                        DesktopMediaInfoText.Text = $"{Path.GetFileName(videoPath)} • {w}×{h} • {dur:mm\\:ss}";
                });
            };
            _desktopVideoWindow.Closed += (_, _) =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    _desktopVideoWindow = null;
                    UpdateDesktopPlaybackButtons();
                    RefreshHomePreviews();
                });
            };

            _desktopVideoWindow.Show();
            var attach = _desktopVideoWindow.AttachToDesktop();
            if (!attach.Success)
            {
                _desktopVideoWindow.Close();
                _desktopVideoWindow = null;
                DesktopPlaybackStatusText.Text = $"Status: Failed — {attach.Message}";
                SetStatus(attach.Message, isError: true);
                MessageBox.Show(attach.Message, "MotionLock Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // Keep MainWindow in foreground and accessible after starting wallpaper.
            Activate();

            DesktopPauseBtn.IsEnabled = true;
            DesktopStopBtn.IsEnabled = true;
            DesktopPauseBtn.Content = "Pause";
            DesktopPlaybackStatusText.Text = $"Status: Playing ({attach.Mode})";
            SetStatus($"Live desktop wallpaper running: {Path.GetFileName(videoPath)}");
        }
        catch (Exception ex)
        {
            AppLogger.Error("DesktopMode", "Failed to start desktop video.", ex);
            DesktopPlaybackStatusText.Text = $"Status: Error — {ex.Message}";
            SetStatus($"Desktop wallpaper error: {ex.Message}", isError: true);
        }
    }

    private void StartPerMonitorVideoWindow(MonitorDisplayInfo monitor, string mediaPath, string stretchMode)
    {
        try
        {
            if (_desktopVideoWindow is not null)
            {
                _desktopVideoWindow.Close();
                _desktopVideoWindow = null;
            }
            if (_perMonitorWindows.TryGetValue(monitor.DeviceName, out var existing))
            {
                existing.Close();
                _perMonitorWindows.Remove(monitor.DeviceName);
            }

            var perSettings = CloneSettingsWithStretch(_settings, stretchMode);
            var win = new PlaybackWindow(mediaPath, PlaybackMode.DesktopWallpaper, perSettings);
            win.PlaybackStateChanged += (state, msg) =>
            {
                Dispatcher.BeginInvoke(() => DesktopPlaybackStatusText.Text = $"{monitor.DisplayLabel}: {state} — {msg}");
            };
            win.Closed += (_, _) =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    _perMonitorWindows.Remove(monitor.DeviceName);
                    UpdateDesktopPlaybackButtons();
                });
            };

            _perMonitorWindows[monitor.DeviceName] = win;
            win.Show();
            var attach = win.AttachToDesktopBounds(monitor.X, monitor.Y, monitor.Width, monitor.Height);
            if (!attach.Success)
            {
                win.Close();
                _perMonitorWindows.Remove(monitor.DeviceName);
                SetStatus(attach.Message, isError: true);
                return;
            }

            Activate();
            UpdateDesktopPlaybackButtons();
            SetStatus($"Applied '{Path.GetFileName(mediaPath)}' to {monitor.DisplayLabel}.");
        }
        catch (Exception ex)
        {
            AppLogger.Error("DesktopMode", $"Failed to start per-monitor wallpaper on {monitor.DeviceName}.", ex);
            SetStatus($"Per-monitor error: {ex.Message}", isError: true);
        }
    }

    private void UpdateDesktopPlaybackButtons()
    {
        bool anyActive = _desktopVideoWindow is not null || _perMonitorWindows.Count > 0;
        DesktopPauseBtn.IsEnabled = anyActive;
        DesktopStopBtn.IsEnabled = anyActive;
        if (!anyActive)
        {
            DesktopPauseBtn.Content = "Pause";
            DesktopPlaybackStatusText.Text = "Status: Stopped";
        }
    }

    public void StopDesktopVideoWindow()
    {
        if (_desktopVideoWindow is not null)
        {
            _desktopVideoWindow.Close();
            _desktopVideoWindow = null;
        }
        foreach (var w in _perMonitorWindows.Values.ToList())
            w.Close();
        _perMonitorWindows.Clear();
        UpdateDesktopPlaybackButtons();
    }

    private void PauseResumeDesktop_Click(object sender, RoutedEventArgs e)
    {
        var targets = new List<PlaybackWindow>();
        if (_desktopVideoWindow is not null) targets.Add(_desktopVideoWindow);
        targets.AddRange(_perMonitorWindows.Values);
        if (targets.Count == 0) return;

        bool anyPlaying = targets.Any(t => t.CurrentState == VideoPlaybackState.Playing);
        foreach (var t in targets)
        {
            if (anyPlaying) t.PausePlayback();
            else t.ResumePlayback();
        }
        DesktopPauseBtn.Content = anyPlaying ? "Resume" : "Pause";
        SetStatus(anyPlaying ? "Desktop wallpaper paused." : "Desktop wallpaper resumed.");
    }

    private void StopDesktopWallpaper_Click(object sender, RoutedEventArgs e)
    {
        StopDesktopVideoWindow();
        SetStatus("Desktop wallpaper stopped.");
        RefreshHomePreviews();
    }

    private void RestoreDesktop_Click(object sender, RoutedEventArgs e)
    {
        _rotationService.Stop();
        _settings.RotationEnabled = false;
        RotationEnabledCheck.IsChecked = false;
        SettingsStore.Save(_settings);

        StopDesktopVideoWindow();
        new WorkerWDesktopHostService().DetachAndRestore(IntPtr.Zero, IntPtr.Zero, DesktopHostMode.None);
        SetStatus("Normal Windows desktop restored.");
        RefreshHomePreviews();
    }

    // Playlist & Rotation handlers
    private void PlaylistCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || PlaylistCombo.SelectedItem is not WallpaperPlaylist pl) return;
        _activePlaylist = pl;
        _settings.ActivePlaylistId = pl.Id;
        SettingsStore.Save(_settings);
        _isInitializing = true;
        SyncPlaylistSettingsToUi();
        _isInitializing = false;
        RefreshRotationPlaylist();
    }

    private void NewPlaylist_Click(object sender, RoutedEventArgs e)
    {
        var name = Microsoft.VisualBasic.Interaction.InputBox("Enter a name for the new playlist:", "New Playlist", $"Playlist {_playlists.Count + 1}");
        if (string.IsNullOrWhiteSpace(name)) return;
        var pl = PlaylistService.CreatePlaylist(_playlists, name);
        PlaylistService.Save(_playlists);
        _activePlaylist = pl;
        _settings.ActivePlaylistId = pl.Id;
        SettingsStore.Save(_settings);

        _isInitializing = true;
        PlaylistCombo.ItemsSource = null;
        PlaylistCombo.ItemsSource = _playlists;
        PlaylistCombo.SelectedItem = _activePlaylist;
        SyncPlaylistSettingsToUi();
        _isInitializing = false;
        RefreshRotationPlaylist();
        SetStatus($"Created playlist '{pl.Name}'.");
    }

    private void RenamePlaylist_Click(object sender, RoutedEventArgs e)
    {
        var name = Microsoft.VisualBasic.Interaction.InputBox("Rename playlist:", "Rename Playlist", _activePlaylist.Name);
        if (!PlaylistService.RenamePlaylist(_activePlaylist, name)) return;
        PlaylistService.Save(_playlists);
        _isInitializing = true;
        PlaylistCombo.ItemsSource = null;
        PlaylistCombo.ItemsSource = _playlists;
        PlaylistCombo.SelectedItem = _activePlaylist;
        _isInitializing = false;
        SetStatus($"Renamed playlist to '{_activePlaylist.Name}'.");
    }

    private void DeletePlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (_playlists.Count <= 1) return;
        var confirm = MessageBox.Show($"Delete playlist '{_activePlaylist.Name}'?", "MotionLock Studio",
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        _playlists.Remove(_activePlaylist);
        PlaylistService.Save(_playlists);
        _activePlaylist = _playlists[0];
        _settings.ActivePlaylistId = _activePlaylist.Id;
        SettingsStore.Save(_settings);

        _isInitializing = true;
        PlaylistCombo.ItemsSource = null;
        PlaylistCombo.ItemsSource = _playlists;
        PlaylistCombo.SelectedItem = _activePlaylist;
        SyncPlaylistSettingsToUi();
        _isInitializing = false;
        RefreshRotationPlaylist();
        SetStatus("Playlist deleted.");
    }

    private void AddSelectedToPlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (DesktopLibraryList.SelectedItem is not MediaLibraryItem item || !item.IsAvailable)
        {
            MessageBox.Show("Select an available media item from 'Select from Library' first.", "MotionLock Studio",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        PlaylistService.AddItem(_activePlaylist, item.Id);
        PlaylistService.Save(_playlists);
        RefreshRotationPlaylist();
        SetStatus($"Added '{item.FileName}' to '{_activePlaylist.Name}'.");
    }

    private void Playlist_PreviewMouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(null);
        var dep = e.OriginalSource as DependencyObject;
        while (dep is not null && dep is not ListBoxItem)
            dep = VisualTreeHelper.GetParent(dep);
        if (dep is ListBoxItem lbi && lbi.DataContext is PlaylistSelectionItem item && item.IsSelected)
        {
            _draggedPlaylistItem = item;
        }
        else
        {
            _draggedPlaylistItem = null;
        }
    }

    private void Playlist_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (e.LeftButton != System.Windows.Input.MouseButtonState.Pressed || _draggedPlaylistItem is null)
            return;
        var pos = e.GetPosition(null);
        if (Math.Abs(pos.X - _dragStartPoint.X) > SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(pos.Y - _dragStartPoint.Y) > SystemParameters.MinimumVerticalDragDistance)
        {
            DragDrop.DoDragDrop(RotationPlaylistBox, _draggedPlaylistItem, DragDropEffects.Move);
        }
    }

    private void Playlist_Drop(object sender, DragEventArgs e)
    {
        if (_draggedPlaylistItem is null) return;
        var dep = e.OriginalSource as DependencyObject;
        while (dep is not null && dep is not ListBoxItem)
            dep = VisualTreeHelper.GetParent(dep);
        if (dep is not ListBoxItem targetLbi || targetLbi.DataContext is not PlaylistSelectionItem targetData)
            return;

        int oldIdx = _activePlaylist.ItemIds.IndexOf(_draggedPlaylistItem.Id);
        int newIdx = _activePlaylist.ItemIds.IndexOf(targetData.Id);
        _draggedPlaylistItem = null;
        if (PlaylistService.ReorderItem(_activePlaylist, oldIdx, newIdx))
        {
            PlaylistService.Save(_playlists);
            RefreshRotationPlaylist();
        }
    }

    private void PlaylistMoveUp_Click(object sender, RoutedEventArgs e)
    {
        if (RotationPlaylistBox.SelectedItem is not PlaylistSelectionItem sel) return;
        int idx = _activePlaylist.ItemIds.IndexOf(sel.Id);
        if (PlaylistService.ReorderItem(_activePlaylist, idx, idx - 1))
        {
            PlaylistService.Save(_playlists);
            RefreshRotationPlaylist();
        }
    }

    private void PlaylistMoveDown_Click(object sender, RoutedEventArgs e)
    {
        if (RotationPlaylistBox.SelectedItem is not PlaylistSelectionItem sel) return;
        int idx = _activePlaylist.ItemIds.IndexOf(sel.Id);
        if (PlaylistService.ReorderItem(_activePlaylist, idx, idx + 1))
        {
            PlaylistService.Save(_playlists);
            RefreshRotationPlaylist();
        }
    }

    private void PlaylistRemoveItem_Click(object sender, RoutedEventArgs e)
    {
        if (RotationPlaylistBox.SelectedItem is not PlaylistSelectionItem sel) return;
        if (PlaylistService.RemoveItem(_activePlaylist, sel.Id))
        {
            PlaylistService.Save(_playlists);
            RefreshRotationPlaylist();
        }
    }

    private void AutoResumeRotation_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        _settings.AutoResumeRotationOnStartup = AutoResumeRotationCheck.IsChecked == true;
        SettingsStore.Save(_settings);
    }

    private void PlaylistItem_CheckedChanged(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        if (RotationPlaylistBox.ItemsSource is IEnumerable<PlaylistSelectionItem> items)
        {
            _activePlaylist.ItemIds = items.Where(i => i.IsSelected).Select(i => i.Id).ToList();
            _activePlaylist.UpdatedUtc = DateTime.UtcNow;
            PlaylistService.Save(_playlists);
            _settings.RotationPlaylistIds = _activePlaylist.ItemIds.ToList();
            SettingsStore.Save(_settings);
        }
    }

    private void RotationOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        _settings.RotationEnabled = RotationEnabledCheck.IsChecked == true;
        SettingsStore.Save(_settings);

        if (_settings.RotationEnabled)
            TryStartRotationFromSettings(silent: false);
        else
            _rotationService.Stop();
    }

    private void RotationCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (RotationOrderCombo.SelectedItem is ComboBoxItem item && item.Tag is string order)
        {
            _activePlaylist.Order = order;
            PlaylistService.Save(_playlists);
            _settings.RotationOrder = order;
            SettingsStore.Save(_settings);
            _rotationService.UpdateOrder(order);
        }
    }

    private void RotationInterval_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (RotationIntervalCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;

        if (tag == "Custom")
        {
            CustomIntervalPanel.Visibility = Visibility.Visible;
            if (int.TryParse(CustomIntervalBox.Text, out int mins) && mins >= 1)
            {
                _activePlaylist.IntervalMinutes = mins;
                PlaylistService.Save(_playlists);
                _settings.RotationIntervalMinutes = mins;
                SettingsStore.Save(_settings);
            }
        }
        else if (int.TryParse(tag, out int preset))
        {
            CustomIntervalPanel.Visibility = Visibility.Collapsed;
            _activePlaylist.IntervalMinutes = preset;
            PlaylistService.Save(_playlists);
            _settings.RotationIntervalMinutes = preset;
            SettingsStore.Save(_settings);
        }
    }

    private void CustomIntervalBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (int.TryParse(CustomIntervalBox.Text, out int mins) && mins >= 1)
        {
            _activePlaylist.IntervalMinutes = mins;
            PlaylistService.Save(_playlists);
            _settings.RotationIntervalMinutes = mins;
            SettingsStore.Save(_settings);
        }
    }

    private void StartRotation_Click(object sender, RoutedEventArgs e)
    {
        _settings.RotationEnabled = true;
        RotationEnabledCheck.IsChecked = true;
        SettingsStore.Save(_settings);
        TryStartRotationFromSettings(silent: false);
    }

    private void TryStartRotationFromSettings(bool silent)
    {
        var playlist = PlaylistService.ResolveAvailableItems(_activePlaylist, _library);

        if (playlist.Count == 0)
        {
            if (!silent)
            {
                MessageBox.Show("Add or check at least one available item in the active playlist first.", "MotionLock Studio",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            return;
        }

        _rotationService.Start(
            playlist,
            _activePlaylist.Order,
            TimeSpan.FromMinutes(Math.Max(1, _activePlaylist.IntervalMinutes)),
            item =>
            {
                Dispatcher.Invoke(() =>
                {
                    _selectedDesktopPath = item.FilePath;
                    ApplyDesktopMedia(item.FilePath);
                });
                return Task.CompletedTask;
            });
    }

    private async void SkipPrevRotation_Click(object sender, RoutedEventArgs e) => await _rotationService.AdvancePreviousAsync();
    private async void SkipNextRotation_Click(object sender, RoutedEventArgs e) => await _rotationService.AdvanceNowAsync();
    private void PauseRotation_Click(object sender, RoutedEventArgs e) => _rotationService.Pause();
    private void ResumeRotation_Click(object sender, RoutedEventArgs e) => _rotationService.Resume();
    private void StopRotation_Click(object sender, RoutedEventArgs e)
    {
        _rotationService.Stop();
        _settings.RotationEnabled = false;
        RotationEnabledCheck.IsChecked = false;
        SettingsStore.Save(_settings);
    }

    private void OnRotationStatusChanged(RotationState state, MediaLibraryItem? current)
    {
        Dispatcher.BeginInvoke(() =>
        {
            SkipPrevBtn.IsEnabled = state != RotationState.Stopped;
            SkipNextBtn.IsEnabled = state != RotationState.Stopped;
            PauseRotationBtn.IsEnabled = state == RotationState.Running;
            ResumeRotationBtn.IsEnabled = state == RotationState.Paused;
            StopRotationBtn.IsEnabled = state != RotationState.Stopped;
            RotationStatusText.Text = state switch
            {
                RotationState.Running => current is not null ? $"Running ({current.FileName})" : "Running",
                RotationState.Paused => "Paused",
                _ => "Stopped"
            };
        });
    }

    // ==================== SCREENSAVER ====================

    private void SaverLibraryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SaverLibraryList.SelectedItem is not MediaLibraryItem item || !item.IsAvailable) return;
        _selectedSaverPath = item.FilePath;
        RefreshScreensaverPreview();
    }

    private void RefreshScreensaverPreview()
    {
        if (!string.IsNullOrWhiteSpace(_selectedSaverPath) && File.Exists(_selectedSaverPath))
        {
            SaverSelectedLabel.Text = Path.GetFileName(_selectedSaverPath);
            ShowStaticThumbnail(_selectedSaverPath, SaverPreviewImage, SaverPreviewEmpty);
        }
        else
        {
            SaverPreviewImage.Source = null;
            SaverPreviewImage.Visibility = Visibility.Collapsed;
            SaverPreviewEmpty.Visibility = Visibility.Visible;
            SaverSelectedLabel.Text = "Screensaver Preview";
        }
    }

    private void SetScreensaver_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedSaverPath) || !File.Exists(_selectedSaverPath))
        {
            MessageBox.Show("Select a photo or video from the list first.", "MotionLock Studio",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _settings.ScreensaverMediaPath = _selectedSaverPath;
        if (MediaLibraryService.IsVideoFile(_selectedSaverPath))
            _settings.VideoPath = _selectedSaverPath;
        SettingsStore.Save(_settings);

        RefreshHomePreviews();
        SetStatus($"Screensaver set to '{Path.GetFileName(_selectedSaverPath)}'. Opening Windows Screen Saver Settings...");
        SystemSettingsLauncher.OpenScreenSaverSettings(out _);
    }

    private void TestScreensaver_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedSaverPath) || !File.Exists(_selectedSaverPath))
        {
            MessageBox.Show("Select a photo or video for the screensaver first.", "MotionLock Studio",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _testSaverWindow?.Close();
        _testSaverWindow = new PlaybackWindow(_selectedSaverPath, PlaybackMode.ScreensaverFull, _settings);
        _testSaverWindow.Closed += (_, _) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                _testSaverWindow = null;
                Activate();
                SetStatus("Returned to MotionLock Studio.");
            });
        };
        _testSaverWindow.Show();
        SetStatus("Testing screensaver. Press Esc, click, or move mouse to exit.");
    }

    private void OpenScreenSaverSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!SystemSettingsLauncher.OpenScreenSaverSettings(out var err))
            MessageBox.Show($"Could not open Screen Saver Settings: {err}", "MotionLock Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    // ==================== MY LIBRARY ====================

    private async void LibRefresh_Click(object sender, RoutedEventArgs e)
    {
        LibRefreshBtn.IsEnabled = false;
        SetStatus("Refreshing My Library...");
        try
        {
            var summary = await MediaLibraryService.RefreshLibraryAsync(_library);
            if (summary.MissingCount > 0)
            {
                var remove = MessageBox.Show(
                    $"{summary.MissingCount} item(s) in My Library point to moved or deleted files.\n\nRemove missing entries from My Library?",
                    "MotionLock Studio — Library Refresh",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (remove == MessageBoxResult.Yes)
                {
                    summary = await MediaLibraryService.RefreshLibraryAsync(_library, removeMissing: true);
                    _settings.RotationPlaylistIds.RemoveAll(id => !_library.Any(i => i.Id == id));
                    SettingsStore.Save(_settings);
                }
            }

            RefreshAllViews();
            SetStatus($"Library refreshed: {summary.AvailableCount} available, {summary.MissingCount} missing, {summary.ThumbnailsRegenerated} thumbnail(s) rebuilt.");
        }
        finally
        {
            LibRefreshBtn.IsEnabled = true;
        }
    }

    private void GoToLibrary_Click(object sender, RoutedEventArgs e) => SelectTab("Library");

    private void LibrarySearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshLibraryLists();

    private void LibraryFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton rb || rb.Tag is not string tag) return;
        _libraryFilter = tag switch
        {
            "Photos" => MediaFilter.Photos,
            "Videos" => MediaFilter.Videos,
            _ => MediaFilter.All
        };
        RefreshLibraryLists();
    }

    private void LibraryGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var item = LibraryGrid.SelectedItem as MediaLibraryItem;
        bool hasValid = item is not null && item.IsAvailable;
        LibUseLockBtn.IsEnabled = hasValid;
        LibUseDesktopBtn.IsEnabled = hasValid;
        LibUseSaverBtn.IsEnabled = hasValid;
        LibDeleteBtn.IsEnabled = item is not null;

        LibrarySelectedInfo.Text = item is null
            ? "Select an item above to assign or remove it."
            : item.IsAvailable
                ? $"{item.FileName} • {item.Resolution} • {item.FileSizeText}"
                : $"{item.FileName} (File moved or unavailable)";
    }

    private void LibUseLock_Click(object sender, RoutedEventArgs e)
    {
        if (LibraryGrid.SelectedItem is not MediaLibraryItem item || !item.IsAvailable) return;
        SelectForLockScreen(item);
        SelectTab("LockScreen");
    }

    private void LibUseDesktop_Click(object sender, RoutedEventArgs e)
    {
        if (LibraryGrid.SelectedItem is not MediaLibraryItem item || !item.IsAvailable) return;
        _selectedDesktopPath = item.FilePath;
        SelectTab("Desktop");
    }

    private void LibUseSaver_Click(object sender, RoutedEventArgs e)
    {
        if (LibraryGrid.SelectedItem is not MediaLibraryItem item || !item.IsAvailable) return;
        _selectedSaverPath = item.FilePath;
        SelectTab("Screensaver");
    }

    private void LibDelete_Click(object sender, RoutedEventArgs e)
    {
        if (LibraryGrid.SelectedItem is not MediaLibraryItem item) return;
        var confirm = MessageBox.Show(
            $"Remove '{item.FileName}' from My Library?\n(Your original file on disk will not be deleted.)",
            "MotionLock Studio",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        MediaLibraryService.DeleteItem(_library, item.Id);
        _settings.RotationPlaylistIds.Remove(item.Id);
        SettingsStore.Save(_settings);

        RefreshAllViews();
        SetStatus($"Removed '{item.FileName}' from My Library.");
    }

    // ==================== SETTINGS ====================

    private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (ThemeCombo.SelectedItem is ComboBoxItem item && item.Tag is string theme)
        {
            _settings.ThemeMode = theme;
            SettingsStore.Save(_settings);
            ThemeService.ApplyTheme(theme);
            SetStatus($"Theme set to {theme}.");
        }
    }

    private void StretchCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (StretchCombo.SelectedItem is ComboBoxItem item && item.Tag is string mode)
        {
            _settings.VideoStretchMode = mode;
            SettingsStore.Save(_settings);
            _desktopVideoWindow?.ApplySettings(_settings);
            StatusRightText.Text = mode switch
            {
                "Fill" => "Stretch (Fill) Active",
                "Uniform" => "Fit Scaling Active",
                _ => "Smart Fill Active"
            };
            SetStatus($"Default scaling set to {mode}.");
        }
    }

    private void StartWithWindows_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        var enable = StartWithWindowsCheck.IsChecked == true;
        if (StartupService.SetEnabled(enable, out var msg))
        {
            _settings.StartWithWindows = enable;
            SettingsStore.Save(_settings);
            SetStatus(msg);
        }
        else
        {
            _isInitializing = true;
            StartWithWindowsCheck.IsChecked = !enable;
            _isInitializing = false;
            SetStatus(msg, isError: true);
        }
    }

    private void HardwareAccel_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        _settings.HardwareAcceleration = HardwareAccelCheck.IsChecked == true;
        SettingsStore.Save(_settings);
        SetStatus($"Hardware video decoding {(_settings.HardwareAcceleration ? "enabled" : "disabled")}.");
    }

    private void AllowFallback_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        _settings.AllowDesktopFallback = AllowFallbackCheck.IsChecked == true;
        SettingsStore.Save(_settings);
        SetStatus($"Safe desktop fallback {(_settings.AllowDesktopFallback ? "enabled" : "disabled")}.");
    }

    // ==================== STATIC THUMBNAIL HELPER ====================

    private void ShowStaticThumbnail(string mediaPath, Image imageControl, TextBlock emptyText)
    {
        string? imageToShow = null;
        if (MediaLibraryService.IsPhotoFile(mediaPath))
        {
            imageToShow = mediaPath;
        }
        else
        {
            var libItem = _library.FirstOrDefault(i =>
                string.Equals(i.FilePath, mediaPath, StringComparison.OrdinalIgnoreCase));
            if (libItem is not null && !string.IsNullOrWhiteSpace(libItem.ThumbnailPath) && File.Exists(libItem.ThumbnailPath))
                imageToShow = libItem.ThumbnailPath;
        }

        if (imageToShow is not null && File.Exists(imageToShow))
        {
            imageControl.Source = LoadBitmapNoLock(imageToShow);
            imageControl.Visibility = Visibility.Visible;
            emptyText.Visibility = Visibility.Collapsed;
        }
        else
        {
            imageControl.Source = null;
            imageControl.Visibility = Visibility.Collapsed;
            emptyText.Visibility = Visibility.Visible;
        }
    }

    private static BitmapImage LoadBitmapNoLock(string filePath)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
        bmp.UriSource = new Uri(Path.GetFullPath(filePath), UriKind.Absolute);
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private void SetStatus(string text, bool isError = false)
    {
        StatusText.Text = text;
        StatusText.Foreground = isError
            ? Brushes.OrangeRed
            : (Brush)Application.Current.Resources["TextSecondaryBrush"];
    }

    protected override void OnClosed(EventArgs e)
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        try { _benchCts?.Cancel(); } catch { }
        _benchCts?.Dispose();
        _benchCts = null;
        _rotationService.Dispose();
        _testSaverWindow?.Close();
        _testSaverWindow = null;
        StopDesktopVideoWindow();
        base.OnClosed(e);
    }
}
