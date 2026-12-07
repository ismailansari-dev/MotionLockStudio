# MotionLock Studio Architecture

## 1. Core Components

- **UI Shell (`MainWindow.xaml` / `MainWindow.xaml.cs`):** Single-instance WPF application (`net10.0-windows10.0.19041.0`) with `Dark / Light / System` themes (`ThemeService`). Never triggers playback on startup or tab navigation.
- **Single-Instance & CLI (`App.xaml.cs`, `SingleInstanceService.cs`, `ScreensaverArgsParser.cs`):** Enforces one dashboard instance via `Local\MotionLockStudio_SingleInstance_Mutex` and NamedPipe activation while allowing `/s` and `/p` screensaver modes independently. Supports `--disable-experimental-lock` for emergency recovery.
- **Desktop Hosting (`IDesktopHostService`, `WorkerWDesktopHostService.cs`):** Isolates experimental Explorer `WorkerW` parenting with non-activating `FallbackBackdrop` and desktop surface restoration.
- **Video & Scaling Engines (`VlcEngineService.cs`, `PlaybackWindow.xaml.cs`, `VideoScalingService.cs`):** Embedded LibVLC decoding with Smart Fill center-crop math, dynamic `SizeChanged`/`DpiChanged`/`DisplaySettingsChanged` recalculation, and photo/video screensaver support.
- **Media Library & Rotation (`MediaLibraryService.cs`, `StaticWallpaperService.cs`, `WallpaperRotationService.cs`):** Central metadata library under `%LOCALAPPDATA%\MotionLockStudio\`, Smart Fill static photo wallpapers, and single-instance background rotation.

## 2. Experimental Lock Screen Architecture (`Services/Experimental/`)

- **`ILockScreenVideoRenderer` & `CleanRoomLogonUiTargetAdapter`:** Clean-room interfaces decoupling UI/settings from any Windows-specific Lock Screen renderer and modeling `LockScreenUserControl`, `RequestCredentialUserControl`, and `DisplayMessageUserControl` scene transitions.
- **`WpfWriteableBitmapXamlTarget` & `RendererHarnessWindow`:** Standalone desktop XAML `Image` / `WriteableBitmap` test harness fed by `MotionLockDecoder.dll` (`NativeMediaFoundationFrameSource`) via `LockScreenFrameRingBuffer` and `ExperimentalLockScreenSessionController`.
- **`WindowsExperimentalLockScreenRenderer`:** Isolated placeholder that enforces `ExperimentalLockScreenGateService` checks and never injects into `LogonUI.exe` or `LockApp.exe`.
- **`ExperimentalLockScreenGateService`:** Checks OS build continuity, crash guard (`ExperimentalLockCrashCount < 2`), `Windows.UI.Logon.dll` / `Windows.UI.Logon.pri` markers, and provides a non-invasive Media Foundation AV1-to-H.264 (`720p` / `1080p`) cache transcoder.
