# Experimental Native Lock Screen Video Renderer — Clean-Room Design

## 1. Architecture Comparison

| Layer | Windhawk Mod (`lock-screen-live-wallpaper`) | MotionLock Studio (Clean-Room Target Architecture) |
| :--- | :--- | :--- |
| **Host / Injection** | Windhawk engine injects a single monolithic `wh.cpp` mod into `LogonUI.exe` (and `LockApp.exe`) | Modular split: `MotionLockStudio.exe` (`asInvoker` UI) + opt-in ACL-hardened `MotionLock.LockHost` (`SYSTEM`) + signed `MotionLock.LockRenderer.dll` (isolated VM only) |
| **UI Thread Sync** | `SetWindowsHookExW(WH_GETMESSAGE)` on `LogonUI Logon Window` | `IXamlBackgroundTarget` abstraction; native `WH_GETMESSAGE` / UI-thread dispatcher step strictly isolated to `LockRenderer.dll` |
| **Video Decoding** | `MFCreateSourceReaderFromURL` -> RGB32 -> `WriteableBitmap` | `ILockScreenFrameSource` (H.264 MP4 first, 720p/1080p bounded, muted/looped) -> `LockScreenFrameRingBuffer` -> `IXamlBackgroundTarget` |
| **Native UI Preservation** | Assigns `WriteableBitmap` to `LockLogonImage` / `SwapLockLogonImage` | Same documented XAML surface concept, leaving clock, date, notifications, and Credential Providers untouched |
| **Fail-Safe & Recovery** | In-process `TripFailSafe` + `pendingStarts` counter | `ExperimentalLockScreenGateService` + `ExperimentalLockScreenSessionController` + `--disable-experimental-lock` emergency CLI |
| **License** | GPL-3.0 | **MIT** (100% clean-room C#/C++ authored independently; zero GPL code copied) |

## 2. Missing Components in Current Project (Roadmap)

1. **Completed in Milestone 1 (This Iteration — Safe & Unit-Tested):**
   - `LockScreenFrameRingBuffer`: Bounded double-buffer for producer/consumer frame synchronization.
   - `ILockScreenFrameSource`: Clean-room decoder lifecycle (`Open`, `TryReadNextFrame`, `Rewind`, `Dispose`).
   - `IXamlBackgroundTarget`: Testable XAML target abstraction (`CaptureOriginal`, `ApplyFrame`, `RestoreOriginal`).
   - `ExperimentalLockScreenSessionController`: Full session state machine, fail-safe teardown, and crash-guard integration.
2. **Milestone 2 (Native C++ Renderer DLL — Isolated VM Only):**
   - Independent C++/WinRT DLL (`MotionLock.LockRenderer.dll`) using Media Foundation `IMFSourceReader` (H.264 first, D3D11VA optional) and `Windows.UI.Xaml.Media.Imaging.WriteableBitmap`.
3. **Milestone 3 (ACL-Hardened `LockHost` Service — Isolated VM Only):**
   - Narrowly scoped `SYSTEM` Windows service with `ProgramFiles` + `ProgramData` strict ACLs, explicit UAC install/uninstall, and out-of-process crash watchdog.
4. **Milestone 4 (Isolated Windows 11 26H2 VM Sign-Off):**
   - Runtime verification of `LogonUI.exe`, PIN/password transition, Windows Hello, sleep/resume, and power telemetry on build `26300.10075`.

## 3. Windows 11 26H2 (`26300.10075`) Compatibility Risks

- **XAML Visual Tree Changes:** Even though `LockLogonImage` and `SwapLockLogonImage` exist in `Windows.UI.Logon.pri`, runtime tree structure or `Image.Source` binding behavior may differ on `26H2`.
- **HVCI / Memory Integrity & Code Signing:** Active on target hardware (`Win32_DeviceGuard = 2,3,4`); any future native DLL must be HVCI-compatible and code-signed.
- **`SYSTEM` Codec Visibility:** `Microsoft.AV1VideoExtension` is a Store/AppX package; H.264 MP4 (via `ExperimentalLockScreenGateService.PrepareCompatibleH264CacheAsync`) is the primary safe format for `SYSTEM` context.

## 4. Native Integration Readiness Audit

| Component | Status | Notes |
| :--- | :--- | :--- |
| `MotionLockDecoder.dll` (C++20 Media Foundation H.264) | **Implemented & Verified** | Outputs muted BGRA32 frames (`720p`/`1080p`), supports rewind & atomic cancel |
| `LockScreenFrameRingBuffer` (3-slot zero-copy + backpressure) | **Implemented & Verified** | Eliminates redundant BGRA copies and producer overrun |
| `WpfWriteableBitmapXamlTarget` & `RendererHarnessWindow` | **Implemented & Verified** | Proves Smart Fill/Fit/Stretch, FPS/RAM telemetry, and original-source restoration |
| `CleanRoomLogonUiTargetAdapter` & `ExperimentalLockScreenGateService` | **Implemented & Verified (Mock/Gate)** | Models `LockScreenUserControl`, `RequestCredentialUserControl`, `DisplayMessageUserControl` |
| Native C++/WinRT `LogonUI.exe` UI-Thread Hook (`WH_GETMESSAGE`) | **Not Implemented (Undocumented)** | Requires `SYSTEM` injection into `LogonUI.exe` and WinRT XAML tree traversal |
| ACL-Hardened `MotionLock.LockHost` `SYSTEM` Service | **Not Implemented (Blocked)** | Deferred until an isolated Windows 11 26H2 VM with snapshot is available |

