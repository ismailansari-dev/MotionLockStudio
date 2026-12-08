# MotionLock Studio — Release Notes

## v1.0.1 (Production Hardening — `production-hardening` branch)

### Physical `WinSta0\Default` Release Validation Summary
- **UI Automation Suite (`Invoke-PhysicalUiaQa.ps1`):** `18/18 PASS` (Diagnostics, 3× 4K AV1 `WorkerW` Apply/Pause/Resume/Stop, Restore Previous Wallpaper, Emergency Stop, Explorer restart recovery, ExitWhileActive `Exited=True, RemainingProcesses=0`).
- **Screensaver Physical QA (`Invoke-ScreensaverPhysicalQa.ps1`):** `7/7 PASS` (`MotionLockStudio.scr` synced, per-user HKCU registration preserving `ScreenSaverIsSecure`, `/p:<HWND>` `MediaPlayed=True, ExitedOnHostClose=True`, 3× `/s` Escape/Mouse-Move exit, `0` orphaned processes).
- **60-Second Benchmark (`Physical_Measured`):** `WinSta0\Default`, `ActiveHostMode=WorkerW`, `D3D11VA Active`, `direct3d11`, `30.06` displayed FPS, `0%` frame loss.
- **600-Second Stability Test (`Physical_Measured`):** `0` lost pictures, `0` errors, all lifecycle cycles completed.

### Release Checklist (`v1.0.1`)
- [x] C++ `MotionLockDecoder.vcxproj` (`Release|x64`) builds with `0` warnings, `0` errors
- [x] `.NET` `MotionLockStudio.sln` (`Release`) builds with `0` warnings, `0` errors
- [x] All `60/60` xUnit tests pass (`CoreServiceTests`)
- [x] Physical `WinSta0\Default` UIA (`18/18`), Screensaver `.scr` (`7/7`), 60s benchmark, and 600s stability runs PASS
- [x] Static installer checks pass (`PrivilegesRequired=lowest`, `AppMutex`, `SHA256SUMS.txt`)
- [x] Security boundaries intact (zero `LogonUI`, `CredentialProvider`, Defender, UAC, or HVCI changes)

### Sprint 3 Performance Measurement & Final Reliability
- **`--benchmark` LibVLC Telemetry Mode (`App.xaml.cs`, `PlaybackWindow.xaml.cs`, `scripts\Invoke-DesktopBenchmark.ps1`):**
  - Collects `PlaybackStartupMs`, `LastRecoveryLatencyMs`, `DecodedVideoFrames`, `DisplayedPictures`, `LostPictures`, `AvgDecodedFps`, `MinDecodedFps`, `AvgDisplayedFps`, `MinDisplayedFps`, `FrameLossPercent`, `ActiveMediaOptions`, CPU delta, Working Set MB, handle count, and `\GPU Engine(*)\Utilization Percentage` (where available).
  - Explicitly distinguishes **Decoded FPS**, **Displayed FPS**, and **Desktop Composition FPS** (`Unavailable (LibVLC HWND presenter does not expose DWM composition timestamps)`).
- **Lifecycle & Concurrency Hardening (`PlaybackWindow.xaml.cs`):**
  - Synchronized `_mediaPlayer`/`_currentMedia` swaps under `_playerLock` and added `_disposed` cleanup inside software-fallback recovery and `OnMediaPlaying` so concurrent close/error callbacks cannot leak `MediaPlayer` instances or `ActivePlayerCount`.
  - Added `PlaybackWindow_MultipleInstances_PauseResumeRestart_And_CloseCleanup_NoLeaks` and `AdaptiveEngine_RepeatedErrors_And_ProfileSwitching_Work` (`45/45` xUnit tests passing).

### Sprint 2 Real-World Validation & Hardening Fixes
- **Adaptive Engine & LibVLC Recovery Hardening (`MotionLockAdaptiveEngine`, `PlaybackWindow`, `VlcEngineService`):**
  - Fixed software fallback recovery in `PlaybackWindow.OnMediaError` so repeated hardware-decode errors actually dispose the failing `MediaPlayer`/`Media` and recreate playback with `:avcodec-hw=none` and `VlcEngineService.GetOrCreate(false)` instead of replaying the old HW-accelerated instance.
  - Added single-flight recovery guard (`_recoveryInProgress`), media-change reset (`BeginMedia`), and per-profile LibVLC media options (`BuildLibVlcMediaOptions` for `Quality`, `Balanced`, `PowerSaver`, `Manual`).
  - Added live `Media.Statistics` polling (`_statsTimer`, stopped on pause and disposed on close) so `ObservedFps` and `ObservedDroppedFrames` feed directly into `MotionLockAdaptiveEngine` and `ProductionDiagnosticsService`.
- **Diagnostics Accuracy (`ProductionDiagnosticsService`):**
  - Distinguishes decoder availability (`MotionLockDecoder.dll`, `libvlc`) from active runtime decoding (`Inactive (Wallpaper Idle)` vs `Active (Hardware DXVA/D3D11)` / `Active (Software)`).
  - Distinguishes detected monitor topology from active multi-monitor rendering, and explicitly flags `WinSta0\exebox-*` as simulated/non-physical.
- **Real-Desktop Benchmark Script (`scripts\Invoke-DesktopBenchmark.ps1`):**
  - Measures process startup/shutdown, working set, handle delta, CPU time, and GPU engine counters over 60 s (configurable), and refuses to mark non-`WinSta0\Default` sessions as physical `WorkerW` validation.

### Highlights (Sprint 1)
- **Production Diagnostics Engine (`ProductionDiagnosticsService`):**
  - Added a dedicated **Diagnostics** navigation view (`Run Diagnostics`, `Export JSON`, `Export TXT`, `Open Folder`) reporting structured `PASS` / `WARNING` / `FAIL` checks across Windows architecture, interactive desktop session, GPU adapter/driver (via Windows Registry), native/LibVLC decoders, Adaptive Engine state, active display topology, and recent errors.
  - Strictly local and privacy-preserving: zero network telemetry, and `AppLogger.RedactPersonalPaths(...)` scrubs `C:\Users\<username>\...` paths to `<USER_PROFILE>` before diagnostics inclusion or export.
- **MotionLock Adaptive Engine (`MotionLockAdaptiveEngine`):**
  - Added user-selectable adaptive profiles in **Settings** (`Auto`, `Quality`, `Balanced`, `PowerSaver`, `Manual`) with explicit status feedback (`AdaptiveStatusText`).
  - Automatically detects hardware decode availability, suspends decoding when playback is paused, monitors frame pacing / decoder failures, and falls back to software decoding or lower FPS caps after repeated decoder errors with clear user-facing notices.
- **Repeatable Installer Validation (`scripts\Test-InstallerValidation.ps1`):**
  - Added an automated static + optional sandboxed live-install validation script checking SHA-256 integrity, PE `FileVersion`/`ProductVersion` (`1.0.0.0`/`1.0.0`), `PrivilegesRequired=lowest`, and `AppMutex`.

### Verification & Testing Boundaries
- **Verified in Sprint 3:** C++ `Release|x64` (`0` warnings, `0` errors), `.NET` `Release` (`0` warnings, `0` errors), `45/45` xUnit tests passing, static installer validation (`SHA-256`, `VersionInfo`, `PrivilegesRequired=lowest`, `AppMutex`), and 15 s `--benchmark` LibVLC telemetry run in `WinSta0\exebox-*` (`PlaybackStartupMs=550`, `DecodedVideoFrames=824`, `AvgDecodedFps=57.68`, `DisplayedPictures=376`, `AvgDisplayedFps=26.28`, `LostPictures=0`, `FrameLossPercent=0%`, labeled `NonPhysicalSession_Inconclusive`).
- **Not verified in this environment:** Physical `WinSta0\Default` desktop `WorkerW` rendering (`IsPhysicalWinSta0Default=False` in automation), 60-second physical desktop playback, physical multi-monitor hardware playback, and live Windows 11 Home disposable installer execution (runtime installation testing remains pending).

---

## v1.0.0 (Published Public Release)
- Clean x64 Windows Installer (`Inno Setup 7.1.1`) and Portable ZIP (`rc2`) with `libvlc\win-arm64`, `libvlc\win-x86`, and `.pdb` symbols excluded.
- Desktop Live Wallpaper Engine (LibVLCSharp + `WorkerW` / Fallback Backdrop), Multi-Monitor scaling, Playlist Editor & Scheduler, My Library, Screensaver (`.scr`), and Static Lock Screen frame export.
- **Known Limitation:** Continuous video on the native Windows 11 Lock Screen / PIN sign-in screen (`LogonUI.exe` / `LockApp.exe`) is **not** supported.
