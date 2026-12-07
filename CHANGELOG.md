# Changelog

All notable changes to MotionLock Studio are documented in this file.

## [1.0.0] - 2026-12-07

### Added
- Minimal Windows 11 5-section UI (**Home**, **Lock Screen**, **Desktop Wallpaper**, **Screensaver**, **My Library**, plus minimal **Settings**).
- **LibVLCSharp** (`3.10.2`) + **VideoLAN.LibVLC.Windows** (`3.0.24`) video engine supporting 4K AV1, HEVC, and H.264 playback.
- **Smart Fill** aspect-ratio-preserving uniform scaling and symmetric center-cropping across 16:9, 16:10, ultrawide, and portrait displays.
- **Desktop Wallpaper** supporting static Smart Fill photos (`SystemParametersInfo`), live muted/looped video (`WorkerW` + safe `FallbackBackdrop`), and **Automatic Wallpaper Rotation** (Sequential/Shuffle, preset & custom intervals).
- **Screensaver** supporting photos and videos with `/s`, `/p`, `/c` CLI flags and `.scr` export.
- **Static Lock Screen Companion** with LibVLC headless frame extraction and WinRT `LockScreen.SetImageFileAsync` + `ms-settings:lockscreen` fallback.
- **Modular Experimental Lock Screen Architecture** (`ILockScreenVideoRenderer`, `ExperimentalLockScreenGateService`, `--disable-experimental-lock` emergency CLI, `720p`/`1080p` Media Foundation H.264 cache helper), strictly disabled by default pending isolated VM verification.
- Single-instance Mutex + NamedPipe activation (`SingleInstanceService`).
