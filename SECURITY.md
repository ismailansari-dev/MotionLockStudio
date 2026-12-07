# MotionLock Studio — Security & Privacy Architecture

## Core Security Guarantees

1. **Standard User Execution (`asInvoker`):**
   - `app.manifest` specifies `requestedExecutionLevel level="asInvoker" uiAccess="false"`.
   - MotionLock Studio never requests Administrator elevation for normal operation.

2. **No System Process Injection or Credential Hooks:**
   - Never injects into `LogonUI.exe`, `LockApp.exe`, `winlogon.exe`, or `lsass.exe`.
   - Never installs custom credential providers or modifies Windows authentication flows.
   - Never alters, disables, or bypasses Windows Defender, Smart App Control, or Credential Guard.

3. **Honest Lock Screen Compatibility:**
   - Windows 11 does not expose a public API for rendering arbitrary video on the secure sign-in / PIN screen.
   - MotionLock Studio does not spoof or replace the sign-in screen. Instead, it integrates with the native Windows Screen Saver host (`/s`, `/p`, `/c`) so Windows itself locks the session and displays the native PIN/password prompt when **"On resume, display logon screen"** is enabled.

4. **Privacy & Local Storage:**
   - Zero telemetry, zero analytics, and zero network requests.
   - All settings and diagnostic logs are stored locally under `%LOCALAPPDATA%\MotionLockStudio\`.
   - No credentials or sensitive personal data are ever stored or logged.
