# MotionLock Studio — Installation & Validation Guide

## Option 1: Windows Installer (Recommended)

1. Download `MotionLockStudio-Setup-1.0.0-win-x64.exe` from the `v1.0.0` release and verify its SHA-256 checksum against `SHA256SUMS.txt`:
   ```powershell
   Get-FileHash .\MotionLockStudio-Setup-1.0.0-win-x64.exe -Algorithm SHA256
   ```
2. Run `MotionLockStudio-Setup-1.0.0-win-x64.exe`. It installs per-user into `%LOCALAPPDATA%\Programs\MotionLockStudio` with lowest privileges (no administrator elevation required) and creates Start Menu shortcuts (plus an optional Desktop shortcut).

**Uninstall Installer Build:**
- Open **Windows Settings -> Apps -> Installed apps -> MotionLock Studio -> Uninstall**, or use the Start Menu **Uninstall MotionLock Studio** shortcut. Your media library, playlists, settings, and Lock Screen backups in `%LOCALAPPDATA%\MotionLockStudio` are preserved.

---

## Option 2: Portable x64 Package (No Installer)

1. Extract `MotionLockStudio-1.0.1-win-x64-portable.zip` to any user-writable folder.
2. Verify its SHA-256 checksum against `SHA256SUMS.txt`:
   ```powershell
   Get-FileHash .\MotionLockStudio-1.0.1-win-x64-portable.zip -Algorithm SHA256
   ```
3. Run `MotionLockStudio.exe`.
4. *(Optional Screensaver)* Copy `MotionLockStudio.scr` (with its accompanying runtime files) or right-click `MotionLockStudio.scr` -> **Install** to open Windows Screen Saver Settings.

**Uninstall Portable Package:**
- Click **Restore Normal Desktop** if active, close MotionLock Studio, and delete the extracted folder.

---

## Repeatable Installer Validation (`scripts\Test-InstallerValidation.ps1`)

Run non-destructive static checks (SHA-256, PE version metadata, `PrivilegesRequired=lowest`, `AppMutex`):
```powershell
.\scripts\Test-InstallerValidation.ps1
```

To run an end-to-end silent install/launch/uninstall check inside a disposable environment (`-ExecuteInDisposableEnv` is opt-in only):
```powershell
.\scripts\Test-InstallerValidation.ps1 -ExecuteInDisposableEnv
```

### Safest Disposable Testing Strategy for Windows 11 Home
Windows 11 Home Single Language does **not** include Windows Sandbox (`WindowsSandbox.exe`). To test the installer safely without overwriting your primary installation or modifying Windows security settings:
1. **Option A (Recommended — External VM Snapshot):** Run `.\scripts\Test-InstallerValidation.ps1 -ExecuteInDisposableEnv` inside a disposable Windows 11 VM (VirtualBox / VMware) with a pre-test snapshot.
2. **Option B (Dedicated Local Standard User Account):** Create a temporary local standard (non-admin) Windows user account (`TestQA`) so `%LOCALAPPDATA%\Programs\MotionLockStudio` and `%LOCALAPPDATA%\MotionLockStudio` are completely isolated from your primary profile, run `.\scripts\Test-InstallerValidation.ps1 -ExecuteInDisposableEnv` there, and delete the test account afterward.

---

## Real Desktop Benchmark (Run in Normal Interactive `WinSta0\Default` PowerShell)

To verify physical `WorkerW` rendering and 60-second LibVLC frame pacing on your normal desktop, run from a regular interactive PowerShell window:
```powershell
.\scripts\Invoke-DesktopBenchmark.ps1 -VideoPath "C:\Users\ismai\Videos\Screen Recordings\Screen Recording 2026-10-18 184224.mp4" -DurationSeconds 60 -Profile Auto
```
Confirm `IsPhysicalInteractive : True` and `VerificationStatus : Physical_Measured` in the output (`WinSta0\exebox-*` sessions are automatically marked `NonPhysicalSession_Inconclusive`).

---

## Building the Installer from Source (Inno Setup 7.1.1)

The `v1.0.0` installer was compiled using **Inno Setup 7.1.1** (`C:\Program Files\Inno Setup 7\ISCC.exe`). `scripts\Build-Installer.ps1` supports both Inno Setup 7 and Inno Setup 6.

1. Install **Inno Setup 7** (or 6) from `https://jrsoftware.org/isinfo.php`.
2. From the repository root, run:
   ```powershell
   .\scripts\Build-Installer.ps1
   ```
   Or invoke `ISCC.exe` directly:
   ```powershell
   & "${env:ProgramFiles}\Inno Setup 7\ISCC.exe" .\installer\MotionLockStudio.iss
   ```
3. Output path: `artifacts\installer\MotionLockStudio-Setup-1.0.0-win-x64.exe`.
