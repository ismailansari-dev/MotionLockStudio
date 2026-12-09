# MotionLock Studio

A clean, modern Windows 11 desktop application built with **.NET 10**, **WPF**, and a native **C++ Media Foundation** decoder for live video & photo desktop wallpapers, multi-monitor layouts, playlists, a Windows video/photo screensaver, and Smart Fill static Lock Screen frame extraction.

> [!IMPORTANT]
> **Native Windows Lock Screen / PIN Sign-In Video Limitation:**  
> Continuous video playback on the native Windows 11 Lock Screen or PIN/password sign-in background (`LogonUI.exe` / `LockApp.exe`) is **NOT supported**. Windows 11 provides no public API for continuous sign-in background video, and MotionLock Studio never injects into, hooks, or modifies protected OS authentication processes. Use **Static Lock Screen Image** + **Screensaver (`On resume, display logon screen`)** for supported Windows 11 lock-screen workflows.

## Screenshots

| Home | Desktop Wallpaper & Rotation |
| :---: | :---: |
| ![Home](docs/screenshots/home.png) | ![Desktop Wallpaper](docs/screenshots/desktop_wallpaper.png) |

| Lock Screen | Screensaver | My Library |
| :---: | :---: | :---: |
| ![Lock Screen](docs/screenshots/lock_screen.png) | ![Screensaver](docs/screenshots/screensaver.png) | ![My Library](docs/screenshots/my_library.png) |

## Features (v1.0.0)

- **Desktop Live Wallpaper:** Plays 4K AV1, H.264, HEVC, MP4, MKV, and static photos behind desktop icons (`WorkerW` + safe `FallbackBackdrop` fallback) with **Fit**, **Smart Fill**, and **Stretch** scaling, default-muted audio + volume slider, error recovery, and one-click **Restore Normal Desktop**.
- **Multi-Monitor Support:** Detects connected displays (`EnumDisplayMonitors`), handles negative monitor coordinates, and supports **Primary**, **All Monitors**, and independent **Per-Monitor** wallpapers and scaling with `DisplaySettingsChanged` cleanup.
- **Playlist Editor & Scheduler:** Named playlists (`playlists.json`) with create/rename/delete, drag-and-drop & Up/Down reordering, Sequential/Shuffle modes, preset & custom intervals, Prev/Next skip, missing-file recovery, and optional startup resume.
- **Screensaver (`/s`, `/p`, `/c`):** Standard Windows `.scr` screensaver modes with Escape/mouse exit and native *"On resume, display logon screen"* integration.
- **Static Lock Screen Companion:** Extracts Smart Fill-cropped JPG frames from video timelines, applies via WinRT `LockScreen.SetImageFileAsync` (or exports for Windows Settings), and backs up/restores the previous Lock Screen image.
- **My Library & First-Run Onboarding:** Central metadata index under `%LOCALAPPDATA%\MotionLockStudio\` with multi-file import, duplicate/unsupported reporting, missing-file refresh, thumbnail caching, search/filtering, and a dismissible first-run guide.
- **Display Diagnostics & Benchmark:** Reports Session 0, `WinSta0\Default`, DWM composition, GPU adapter, and screen-capture capabilities, with an in-app 720p/1080p/4K benchmark and JSON/CSV export.
- **Production Diagnostics Engine:** Privacy-preserving local health checks (`PASS` / `WARNING` / `FAIL`) for Windows version/architecture, GPU driver, decoders, monitor topology, Adaptive Engine, and redacted playback errors with JSON/TXT export.
- **MotionLock Adaptive Engine:** Detects hardware decoding support, manages quality/performance profiles (`Auto`, `Quality`, `Balanced`, `PowerSaver`, `Manual`), suspends decoding when paused, monitors frame pacing, and falls back to software decoding on repeated decoder failures with explicit user notices.

## Windows 11 Requirements

- **OS:** Windows 11 (x64, version 22H2 / 24H2 / 26H2)
- **Privileges:** Standard user account (per-user install to `%LOCALAPPDATA%\Programs\MotionLockStudio`; no administrator rights required)
- **Hardware:** DirectX 11/hardware video decode capable GPU recommended for 4K playback

## Installation (v1.0.1)

Download the release assets from the GitHub Releases page and verify checksums against `SHA256SUMS.txt`:

1. **Windows Installer (Recommended):**
   - Run `MotionLockStudio-Setup-1.0.2-win-x64.exe` (per-user install, Start Menu shortcuts, optional Desktop shortcut, and uninstaller).
   - Uninstall anytime via **Windows Settings -> Apps -> Installed apps -> MotionLock Studio** (preserves user library, playlists, settings, and Lock Screen backups in `%LOCALAPPDATA%\MotionLockStudio`).
2. **Portable x64 ZIP:**
   - Extract `MotionLockStudio-1.0.2-win-x64-portable.zip` to any user-writable folder and run `MotionLockStudio.exe`.

## Building from Source

Prerequisites: **.NET 10 SDK**, **Visual Studio 2022 Build Tools** (Desktop development with C++), and optionally **Inno Setup 7.1.1** (or 6) for the installer. See [BUILD.md](BUILD.md) for details.

```powershell
MSBuild.exe .\MotionLockStudio.NativeDecoder\MotionLockDecoder.vcxproj /p:Configuration=Release /p:Platform=x64
dotnet build .\MotionLockStudio.sln -c Release
dotnet test .\MotionLockStudio.Tests\MotionLockStudio.Tests.csproj -c Release --no-build
dotnet publish .\MotionLockStudio\MotionLockStudio.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o .\artifacts\publish
.\scripts\Build-Installer.ps1
```

## Verification & Testing Boundaries

| Area | Status | Notes |
| :--- | :--- | :--- |
| C++ & .NET Release builds + 68 automated unit tests | **Verified** | 0 warnings, 0 errors; 68/68 passing on `production-hardening-v1.0.2` |
| Packaging, x64-only filtering, SHA-256 manifests | **Verified** | Clean x64 portable ZIP (`1.0.2`) & Inno Setup 7.1.1 EXE (`0` PDB, `0` x86/ARM64, `LICENSE` + `THIRD_PARTY_NOTICES.md` included) |
| Physical `WinSta0\Default` UIA, `.scr`, 60s benchmark & 600s stability | **Verified** | Windows 11 Home Single Language 26H2 (`2880×1800`, Intel Arc 130T): UIA `18/18` PASS, Screensaver `.scr` `7/7` PASS (`/s`, `/p:HWND`, `/c`), 60s `D3D11VA` (`30.06` FPS, `0%` loss), 600s `0` lost pictures |
| Physical multi-monitor `WorkerW` composition & Windows 11 Pro | **Not Verified Here** | Only 1 physical display on Windows 11 Home Single Language here (virtual 3-monitor topology unit-tested) |
| Native Windows Lock Screen / PIN-screen continuous video | **Unsupported** | Blocked by Windows 11 platform security boundaries |

- **Code Signing:** Release binaries are currently unsigned; SmartScreen may prompt until signed with a trusted certificate.

## Contributing & License

Contributions are welcome! Please read [CONTRIBUTING.md](CONTRIBUTING.md), [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md), and [SECURITY.md](SECURITY.md) before opening a pull request.

- **Architecture & Feasibility:** [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md), [docs/LOCKSCREEN_FEASIBILITY.md](docs/LOCKSCREEN_FEASIBILITY.md)
- **License:** MIT License ([LICENSE](LICENSE))
- **Third-Party Notices:** `LibVLCSharp` / `VideoLAN.LibVLC.Windows` (LGPL-2.1) in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)
