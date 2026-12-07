# Windows 11 26H2 Native Lock Screen & Sign-In Background Feasibility Report

**Target OS Audited:** Microsoft Windows 11 Home Single Language (`CoreSingleLanguage`), DisplayVersion `26H2`, Build `26300.10075`  
**System Binaries Audited:** `LogonUI.exe` (`10.0.26100.10068`, `IsOSBinary=True`), `LockApp.exe` (`10.0.26100.10068`, `IsOSBinary=True`), `Windows.UI.Logon.dll`, `Windows.UI.Logon.pri`  
**Security Posture Observed:** HVCI / Memory Integrity active (`Win32_DeviceGuard.SecurityServicesRunning = 2, 3, 4`), Smart App Control (`SmartAppControlState = 0`)

---

## 1. Publicly Supported APIs (Implemented & Shipping)

| Capability | Public API / Mechanism | Status in MotionLock Studio |
| --- | --- | --- |
| Static Windows Lock Screen image | `Windows.System.UserProfile.LockScreen.SetImageFileAsync(...)` | **Supported & Implemented** in `WindowsLockScreenService` with automatic backup (`PreviousBackupPath`), capability reporting (`GetCapabilityReport()`), and `RestorePreviousLockScreenAsync()`. |
| Video & Photo Desktop Live Wallpaper | `WorkerW` / `Progman` (`SendMessageTimeout` `0x052C`) + LibVLC / WPF | **Supported & Implemented** in `DesktopHostService` / `WallpaperHostWindow` with multi-monitor support and automatic restore. |
| Video & Photo Screensaver | Standard Win32 `.scr` executable (`/s`, `/c`, `/p <hwnd>`) | **Supported & Implemented** via `MotionLockStudio.scr`. |
| Hardware-Accelerated Video Decode | Media Foundation (`MFCreateSourceReaderFromURL`) & LibVLC | **Supported & Implemented** (`MotionLockDecoder.dll` + `LibVLCSharp.WPF`). |

---

## 2. Documented Windows Extension Points (Evaluated, Not Suitable for Background Video)

1. **`ICredentialProvider` / `ICredentialProviderCredential2`:**
   - **Documented scope:** Adds custom authentication tiles, user/credential fields, and bitmaps (`GetBitmapValue`) inside the credential UI.
   - **Limitation:** Does **not** provide access to the full-screen `LogonUI.exe` background XAML visual tree behind the credential card, nor does it render video on the pre-credential Lock Screen (`LockApp.exe`).
2. **`Windows.ApplicationModel.LockScreen` (`LockApplicationHost`):**
   - **Documented scope:** Deprecated/legacy UWP lock-screen app model for custom lock-screen hosts.
   - **Limitation:** Does not render behind the native Windows 11 `LogonUI.exe` credential/PIN UI on modern Windows 11 builds.
3. **Group Policy / MDM (`Personalization` CSP `LockScreenImageUrl`):**
   - **Documented scope:** Enterprise static image policy; not available as a continuous video API and not applicable to `CoreSingleLanguage` Home editions.

---

## 3. Undocumented Internals (Observed on Windows 11 26H2 `26300.10075`)

Inspection of the local system binaries confirms the internal structure that third-party hook-based tools target:
- `Windows.UI.Logon.dll` contains symbol/string markers: `LockLogonImage`, `LockScreenUserControl`, `RequestCredentialUserControl`, `DisplayMessageUserControl`.
- `Windows.UI.Logon.pri` contains XAML/resource markers: `LockLogonImage`, `SwapLockLogonImage`, `LockScreenUserControl`, `RequestCredentialUserControl`, `DisplayMessageUserControl`.
- `LogonUI.exe` and `LockApp.exe` run as protected OS binaries (`IsOSBinary=True`) inside the Winlogon / Secure Desktop / AppContainer boundary (`SYSTEM` / isolated session context).

**Why `ExperimentalLockScreenGateService` Keeps Native Integration Disabled:**
- No public Microsoft API exists to attach a `MediaElement`, `SwapChainPanel`, or `WriteableBitmap` behind `LockLogonImage` / `SwapLockLogonImage` inside `LogonUI.exe` or `LockApp.exe`.
- MotionLock Studio's clean-room native C++ decoder (`MotionLockDecoder.dll`), ring buffer (`LockScreenFrameRingBuffer`), and renderer abstraction (`ILockScreenVideoRenderer` / `WindowsExperimentalLockScreenRenderer`) are verified only in isolated desktop windows, **never** inside `LogonUI.exe` or `LockApp.exe`.

---

## 4. Unsupported Approaches (Explicitly Excluded from MotionLock Studio)

- **DLL injection or API hooking into `LogonUI.exe` or `LockApp.exe`** (e.g., Windhawk-style symbol hooking of `Windows.UI.Logon.dll`).
- **Installing `SYSTEM` services or kernel/display drivers** to overlay or intercept the Secure Desktop (`WinSta0\Winlogon`).
- **Modifying OS system binaries, `.pri` resources, or registry authentication providers** to spoof or bypass `LogonUI.exe`.
- **Disabling HVCI / Memory Integrity, Defender, Smart App Control, Secure Boot, or UAC.**

---

## 5. Security, Stability & Compatibility Risks

| Risk Category | Impact on Windows 11 26H2 (`26300.10075`) |
| --- | --- |
| **OS Build Brittleness** | `Windows.UI.Logon.dll` and `Windows.UI.Logon.pri` layouts and internal class/symbol names change across cumulative updates (`26100` -> `26300`), causing crashes or blank sign-in screens if hooked. |
| **HVCI / PPL / Code Integrity** | With HVCI active (`SecurityServicesRunning = 2, 3, 4`), unsigned or unverified code injection into protected logon processes is blocked or flagged by Defender/EDR. |
| **Authentication Lockout** | A crash or deadlock in `LogonUI.exe` / `LockApp.exe` can prevent PIN/password entry and lock the user out of the desktop session. |
| **Decoder Isolation (`SYSTEM` Context)** | Hardware GPU/Media Foundation extensions (`Microsoft.AV1VideoExtension`, user-mode drivers) behave differently under `SYSTEM` / Winlogon compared to the interactive user session. |

**Conclusion:** Static Lock Screen image replacement (including extracting frames from video and restoring the previous Lock Screen image) is the only officially supported, safe Lock Screen mechanism on Windows 11 26H2. Continuous native video on the Lock Screen and PIN/password sign-in background remains **unsupported** without undocumented OS process hooking and is intentionally gated off in MotionLock Studio.
