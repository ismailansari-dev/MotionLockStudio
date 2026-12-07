# Contributing to MotionLock Studio

Thank you for helping improve MotionLock Studio!

## Development Rules & Safety Boundaries

1. **No Security Bypasses:** Never submit code that disables Windows Defender, Smart App Control, HVCI, Secure Boot, UAC, or Windows Update.
2. **No Authentication Tampering:** Never hook, intercept, replace, or spoof Windows PIN/password/Windows Hello credential entry.
3. **Experimental Lock Screen Isolation:** Any experimental Lock Screen renderer work must remain isolated behind `ILockScreenVideoRenderer`, disabled by default, and tested only inside an isolated VM with a recoverable snapshot.
4. **License Hygiene:** MotionLock Studio is MIT-licensed. Do **not** copy GPL-3.0 code into this repository.

## Workflow

1. Fork the repository and create a feature branch.
2. Build and test locally:
   ```powershell
   dotnet build .\MotionLockStudio.sln -c Release
   dotnet test .\MotionLockStudio.sln -c Release --no-build
   ```
3. Ensure no personal file paths, test videos, logs, or signing keys are included in your diff.
4. Open a Pull Request using the PR template.
