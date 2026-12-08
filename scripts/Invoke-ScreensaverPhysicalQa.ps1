param(
    [Parameter(Mandatory = $false)]
    [string]$ExePath = "$env:LOCALAPPDATA\Programs\MotionLockStudio\MotionLockStudio.exe",

    [Parameter(Mandatory = $false)]
    [string]$ScrPath = "$env:LOCALAPPDATA\Programs\MotionLockStudio\MotionLockStudio.scr",

    [Parameter(Mandatory = $false)]
    [string]$VideoPath = "C:\wallpaper\4k Red Bull 2026 RB22 Live Wallpaper _ With Download Link 4k _ F1 _ Max Verstappen _ 3840x2160 UHD_2160p.mp4",

    [int]$Iterations = 3,

    [string]$OutputJson = "artifacts\qa_reports\screensaver_physical_qa.json"
)

$ErrorActionPreference = "Stop"

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class ScrWinStaProbe {
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetProcessWindowStation();
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetThreadDesktop(uint dwThreadId);
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool GetUserObjectInformationW(IntPtr hObj, int nIndex, StringBuilder pvInfo, int nLength, out int lpnLengthNeeded);

    [DllImport("user32.dll")]
    public static extern bool SetCursorPos(int X, int Y);

    [DllImport("user32.dll")]
    public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    private delegate bool EnumChildProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr hwndParent, EnumChildProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    public static bool HasChildWindowForPid(IntPtr parentHwnd, int pid) {
        bool found = false;
        EnumChildWindows(parentHwnd, (child, lp) => {
            uint cPid;
            GetWindowThreadProcessId(child, out cPid);
            if (cPid == (uint)pid) { found = true; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public static string GetCurrentDesktopSession() {
        return GetObjectName(GetProcessWindowStation()) + "\\" + GetObjectName(GetThreadDesktop(GetCurrentThreadId()));
    }
    private static string GetObjectName(IntPtr h) {
        if (h == IntPtr.Zero) return "Unknown";
        var sb = new StringBuilder(256);
        int needed;
        return GetUserObjectInformationW(h, 2, sb, sb.Capacity * 2, out needed) ? sb.ToString() : "Unknown";
    }
}
"@

$sessionName = [ScrWinStaProbe]::GetCurrentDesktopSession()
$isWinSta0Default = $sessionName.Equals("WinSta0\Default", [StringComparison]::OrdinalIgnoreCase)

function Write-ScrReport {
    param($payload)
    $dir = Split-Path -Parent $OutputJson
    if (-not [string]::IsNullOrWhiteSpace($dir) -and -not (Test-Path $dir)) {
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
    }
    $payload | ConvertTo-Json -Depth 6 | Set-Content -Path $OutputJson -Encoding UTF8
    $payload | ConvertTo-Json -Depth 6
}

if (-not $isWinSta0Default) {
    Write-ScrReport ([ordered]@{
        VerificationStatus = "Blocked_NotWinSta0Default"
        DesktopSession     = $sessionName
        IsWinSta0Default   = $false
        ScrExists          = (Test-Path $ScrPath)
        ScrBytes           = if (Test-Path $ScrPath) { (Get-Item $ScrPath).Length } else { 0 }
        ExeBytes           = if (Test-Path $ExePath) { (Get-Item $ExePath).Length } else { 0 }
        Blocker            = "Current session '$sessionName' is not physical 'WinSta0\Default'. Refusing to report physical screensaver UI/desk.cpl/idle tests from an isolated session."
        Steps              = @()
    })
    exit 3
}

if (-not (Test-Path $ScrPath)) { throw "MotionLockStudio.scr not found at $ScrPath" }
if (-not (Test-Path $VideoPath)) { throw "Video file not found at $VideoPath" }

Add-Type -AssemblyName System.Windows.Forms

# Backup original screensaver registry values
$deskKey = "HKCU:\Control Panel\Desktop"
$origProps = Get-ItemProperty -Path $deskKey -ErrorAction Stop
$origScr = $origProps.'SCRNSAVE.EXE'
$origActive = $origProps.ScreenSaveActive
$origTimeout = $origProps.ScreenSaveTimeOut
$origSecure = $origProps.ScreenSaverIsSecure

$steps = New-Object System.Collections.Generic.List[object]
function Add-Step([string]$name, [bool]$ok, [string]$details) {
    $steps.Add([ordered]@{ Step = $name; Status = if ($ok) { "PASS" } else { "FAIL" }; Details = $details })
}

try {
    # Ensure ScreensaverMediaPath is set
    $settingsPath = Join-Path $env:LOCALAPPDATA "MotionLockStudio\settings.json"
    if (Test-Path $settingsPath) {
        $cfg = Get-Content $settingsPath -Raw | ConvertFrom-Json
        $cfg.ScreensaverMediaPath = $VideoPath
        $cfg | ConvertTo-Json -Depth 10 | Set-Content -Path $settingsPath -Encoding UTF8
    }

    # 1. Verify .scr matches .exe size
    $scrLen = (Get-Item $ScrPath).Length
    $exeLen = (Get-Item $ExePath).Length
    Add-Step "ScrBinarySynced" ($scrLen -eq $exeLen) "ScrBytes=$scrLen, ExeBytes=$exeLen"

    # 2. Register SCRNSAVE.EXE (per-user, never touching ScreenSaverIsSecure)
    Set-ItemProperty -Path $deskKey -Name "SCRNSAVE.EXE" -Value $ScrPath
    Set-ItemProperty -Path $deskKey -Name "ScreenSaveActive" -Value "1"
    $afterSecure = (Get-ItemProperty -Path $deskKey -Name ScreenSaverIsSecure).ScreenSaverIsSecure
    Add-Step "PerUserRegistrationPreservesSecurity" ($afterSecure -eq $origSecure) "SCRNSAVE.EXE=$ScrPath, ScreenSaverIsSecure=$afterSecure"

    # 3. Test /p:<HWND> inside a real host Form using UseShellExecute=$false (CreateProcess, matching Windows desk.cpl)
    $logPath = Join-Path $env:LOCALAPPDATA "MotionLockStudio\logs\app.log"
    $prevLogBefore = if (Test-Path $logPath) { (Get-Content $logPath).Count } else { 0 }
    $hostForm = New-Object System.Windows.Forms.Form
    $hostForm.Width = 320
    $hostForm.Height = 200
    $hostForm.Text = "PreviewHost"
    $hostForm.Show()
    [System.Windows.Forms.Application]::DoEvents()

    $psiPrev = New-Object System.Diagnostics.ProcessStartInfo($ScrPath, "/p:$($hostForm.Handle.ToInt64())")
    $psiPrev.UseShellExecute = $false
    $pPrev = [System.Diagnostics.Process]::Start($psiPrev)

    $prevModeSeen = $false
    $prevMediaPlayed = $false
    $prevChildAttached = $false
    $prevFailureReason = "None"
    $prevDeadline = (Get-Date).AddSeconds(35)
    while ((Get-Date) -lt $prevDeadline) {
        if ($pPrev.HasExited) {
            $prevFailureReason = "ExitedEarly(ExitCode=$($pPrev.ExitCode))"
            break
        }
        if (-not $prevChildAttached) {
            $prevChildAttached = [ScrWinStaProbe]::HasChildWindowForPid($hostForm.Handle, $pPrev.Id)
        }
        $newPrevLines = if (Test-Path $logPath) { (Get-Content $logPath | Select-Object -Skip $prevLogBefore) -join "`n" } else { "" }
        if ($newPrevLines -match 'Mode=Preview') { $prevModeSeen = $true }
        if ($newPrevLines -match 'Cannot start /p preview') {
            $prevFailureReason = "MissingOrInvalidMedia"
            break
        }
        if ($newPrevLines -match 'EncounteredError|Unable to start video playback') {
            $prevFailureReason = "DecoderFailure"
            break
        }
        if ($prevModeSeen -and ($newPrevLines -match 'Media playing:')) {
            $prevMediaPlayed = $true
            break
        }
        Start-Sleep -Milliseconds 350
    }
    if (-not $prevMediaPlayed -and $prevFailureReason -eq "None") {
        $prevFailureReason = "StartupTimeout(35s)"
    }

    $prevRunning = -not $pPrev.HasExited
    if (-not $prevChildAttached) {
        $prevChildAttached = [ScrWinStaProbe]::HasChildWindowForPid($hostForm.Handle, $pPrev.Id)
    }
    $hostForm.Close()
    $hostForm.Dispose()
    [System.Windows.Forms.Application]::DoEvents()
    $prevExitedClean = $pPrev.WaitForExit(6000)
    if (-not $prevExitedClean) { $pPrev.Kill() }
    Add-Step "PreviewHwndMode" ($prevRunning -and $prevModeSeen -and $prevChildAttached -and $prevMediaPlayed -and $prevExitedClean) "RunningWhileOpen=$prevRunning, ModePreview=$prevModeSeen, ChildAttachedToHost=$prevChildAttached, MediaPlayed=$prevMediaPlayed, ExitedOnHostClose=$prevExitedClean, FailureReason=$prevFailureReason"

    # 4. Test /s 3x with Escape and Mouse-Move exit + verify Media playing in app.log
    for ($i = 1; $i -le $Iterations; $i++) {
        $logBefore = if (Test-Path $logPath) { (Get-Content $logPath).Count } else { 0 }
        $psiScr = New-Object System.Diagnostics.ProcessStartInfo($ScrPath, "/s")
        $psiScr.UseShellExecute = $false
        $pScr = [System.Diagnostics.Process]::Start($psiScr)

        # Wait up to 20s for Media playing: while verifying process remains running
        $mediaPlayed = $false
        $deadline = (Get-Date).AddSeconds(20)
        while ((Get-Date) -lt $deadline) {
            if ($pScr.HasExited) { break }
            $newLines = if (Test-Path $logPath) { (Get-Content $logPath | Select-Object -Skip $logBefore) -join "`n" } else { "" }
            if ($newLines -match 'Media playing:') {
                $mediaPlayed = $true
                break
            }
            Start-Sleep -Milliseconds 400
        }

        # Allow 1.5s active playback + input guard settle before sending user input
        if (-not $pScr.HasExited) { Start-Sleep -Milliseconds 1500 }
        $runningBeforeInput = -not $pScr.HasExited

        if ($runningBeforeInput) {
            if ($i % 2 -eq 1) {
                [ScrWinStaProbe]::keybd_event(0x1B, 0, 0, [UIntPtr]::Zero)
                [ScrWinStaProbe]::keybd_event(0x1B, 0, 2, [UIntPtr]::Zero)
            } else {
                $cur = [System.Windows.Forms.Cursor]::Position
                [ScrWinStaProbe]::SetCursorPos($cur.X + 80, $cur.Y + 80)
            }
        }
        $exited = $pScr.WaitForExit(8000)
        if (-not $exited) { $pScr.Kill() }
        Add-Step "FullScreenScr_Iter$i" ($runningBeforeInput -and $exited -and $mediaPlayed) "RunningBeforeInput=$runningBeforeInput, ExitedOnInput=$exited, MediaPlayed=$mediaPlayed"
    }

    # 5. Verify no orphaned processes
    $orphans = @(Get-Process -Name "MotionLockStudio" -ErrorAction SilentlyContinue).Count
    Add-Step "NoOrphanedProcesses" ($orphans -eq 0) "OrphanCount=$orphans"
}
finally {
    # Restore user's original screensaver registry settings
    if ($null -ne $origScr) { Set-ItemProperty -Path $deskKey -Name "SCRNSAVE.EXE" -Value $origScr }
    else { Remove-ItemProperty -Path $deskKey -Name "SCRNSAVE.EXE" -ErrorAction SilentlyContinue }

    if ($null -ne $origActive) { Set-ItemProperty -Path $deskKey -Name "ScreenSaveActive" -Value $origActive }
    if ($null -ne $origTimeout) { Set-ItemProperty -Path $deskKey -Name "ScreenSaveTimeOut" -Value $origTimeout }
    if ($null -ne $origSecure) { Set-ItemProperty -Path $deskKey -Name "ScreenSaverIsSecure" -Value $origSecure }
}

$failed = @($steps | Where-Object { $_.Status -ne "PASS" }).Count
Write-ScrReport ([ordered]@{
    VerificationStatus = if ($failed -eq 0) { "PASS" } else { "FAIL" }
    DesktopSession     = $sessionName
    IsWinSta0Default   = $true
    PassedSteps        = @($steps | Where-Object { $_.Status -eq "PASS" }).Count
    FailedSteps        = $failed
    Steps              = $steps
})
if ($failed -gt 0) { exit 1 }
exit 0
