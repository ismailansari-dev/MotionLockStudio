param(
    [Parameter(Mandatory = $false)]
    [string]$ExePath = "$env:LOCALAPPDATA\Programs\MotionLockStudio\MotionLockStudio.exe",

    [Parameter(Mandatory = $false)]
    [string]$VideoPath = "C:\wallpaper\4k Red Bull 2026 RB22 Live Wallpaper _ With Download Link 4k _ F1 _ Max Verstappen _ 3840x2160 UHD_2160p.mp4",

    [int]$Iterations = 3,

    [string]$ArtifactDir = "artifacts\qa_reports\uia_runs",

    [string]$OutputJson = "artifacts\qa_reports\physical_uia_qa.json"
)

$ErrorActionPreference = "Stop"

Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class WinStaProbe {
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetProcessWindowStation();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetThreadDesktop(uint dwThreadId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool GetUserObjectInformationW(IntPtr hObj, int nIndex, StringBuilder pvInfo, int nLength, out int lpnLengthNeeded);

    [DllImport("user32.dll")]
    public static extern IntPtr GetParent(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr hwndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    public static string GetCurrentDesktopSession() {
        string ws = GetObjectName(GetProcessWindowStation());
        string dt = GetObjectName(GetThreadDesktop(GetCurrentThreadId()));
        return ws + "\\" + dt;
    }

    private static string GetObjectName(IntPtr handle) {
        if (handle == IntPtr.Zero) return "Unknown";
        var sb = new StringBuilder(256);
        int needed;
        if (GetUserObjectInformationW(handle, 2, sb, sb.Capacity * 2, out needed))
            return sb.ToString();
        return "Unknown";
    }

    public static List<string> FindProcessPlaybackWindows(int pid) {
        var found = new List<string>();
        EnumWindows((hWnd, lParam) => {
            uint wPid;
            GetWindowThreadProcessId(hWnd, out wPid);
            if (wPid == (uint)pid) {
                var title = new StringBuilder(256);
                GetWindowText(hWnd, title, 256);
                var cls = new StringBuilder(128);
                GetClassName(hWnd, cls, 128);
                found.Add(string.Format("0x{0:X}|Parent=0x{1:X}|Visible={2}|Class={3}|Title={4}",
                    hWnd.ToInt64(), GetParent(hWnd).ToInt64(), IsWindowVisible(hWnd), cls, title));
            }
            EnumChildWindows(hWnd, (child, cp) => {
                uint cPid;
                GetWindowThreadProcessId(child, out cPid);
                if (cPid == (uint)pid) {
                    IntPtr parent = GetParent(child);
                    var cls = new StringBuilder(128);
                    GetClassName(child, cls, 128);
                    var pCls = new StringBuilder(128);
                    if (parent != IntPtr.Zero) GetClassName(parent, pCls, 128);
                    found.Add(string.Format("CHILD:0x{0:X}|Parent=0x{1:X}({2})|Visible={3}|Class={4}",
                        child.ToInt64(), parent.ToInt64(), pCls, IsWindowVisible(child), cls));
                }
                return true;
            }, IntPtr.Zero);
            return true;
        }, IntPtr.Zero);
        return found;
    }
}
"@

$sessionName = [WinStaProbe]::GetCurrentDesktopSession()
$isWinSta0Default = $sessionName.Equals("WinSta0\Default", [StringComparison]::OrdinalIgnoreCase)

if (-not (Test-Path $ArtifactDir)) {
    New-Item -ItemType Directory -Path $ArtifactDir -Force | Out-Null
}

function Write-QaOutput {
    param($payload)
    $outDir = Split-Path -Parent $OutputJson
    if (-not [string]::IsNullOrWhiteSpace($outDir) -and -not (Test-Path $outDir)) {
        New-Item -ItemType Directory -Path $outDir -Force | Out-Null
    }
    $payload | ConvertTo-Json -Depth 6 | Set-Content -Path $OutputJson -Encoding UTF8
    $payload | ConvertTo-Json -Depth 6
}

if (-not $isWinSta0Default) {
    $blockedPayload = [ordered]@{
        VerificationStatus   = "Blocked_NotWinSta0Default"
        DesktopSession       = $sessionName
        IsWinSta0Default     = $false
        ExePath              = $ExePath
        VideoPath            = $VideoPath
        IterationsRequested  = $Iterations
        Blocker              = "Current session '$sessionName' is not physical 'WinSta0\Default'. Refusing to report or simulate physical UI Automation tests from an isolated session."
        Steps                = @()
    }
    Write-QaOutput $blockedPayload
    exit 3
}

if (-not (Test-Path $ExePath)) {
    throw "MotionLockStudio executable not found: $ExePath"
}
if (-not (Test-Path $VideoPath)) {
    throw "Video file not found: $VideoPath"
}

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

function Capture-FailureEvidence {
    param([string]$StepName)
    $stamp = Get-Date -Format "yyyyMMdd_HHmmss"
    $shotPath = Join-Path $ArtifactDir ("fail_{0}_{1}.png" -f ($StepName -replace '[^a-zA-Z0-9_-]', '_'), $stamp)
    try {
        $bounds = [System.Windows.Forms.SystemInformation]::VirtualScreen
        $bmp = New-Object System.Drawing.Bitmap($bounds.Width, $bounds.Height)
        $gfx = [System.Drawing.Graphics]::FromImage($bmp)
        $gfx.CopyFromScreen($bounds.Left, $bounds.Top, 0, 0, $bmp.Size)
        $bmp.Save($shotPath, [System.Drawing.Imaging.ImageFormat]::Png)
        $gfx.Dispose()
        $bmp.Dispose()
    }
    catch {
        $shotPath = "ScreenshotCaptureFailed: $($_.Exception.Message)"
    }

    $logTail = @()
    $logDir = Join-Path $env:LOCALAPPDATA "MotionLockStudio\logs"
    if (Test-Path $logDir) {
        $latest = Get-ChildItem -Path $logDir -Filter "app_*.log" -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if ($null -ne $latest) {
            $logTail = @(Get-Content -Path $latest.FullName -Tail 30 -ErrorAction SilentlyContinue)
        }
    }
    return [ordered]@{
        Screenshot = $shotPath
        LogTail    = $logTail
    }
}

$script:LastSuccessfulUiaOp = "None"

function Get-ProcessScopedMainWindow {
    param([System.Diagnostics.Process]$Process, [int]$TimeoutSec = 25)
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    while ((Get-Date) -lt $deadline) {
        $Process.Refresh()
        if ($Process.HasExited) {
            throw "Target process exited (PID=$($Process.Id), ExitCode=$($Process.ExitCode)) before MainWindowHandle became ready."
        }
        if ($Process.MainWindowHandle -ne [IntPtr]::Zero) {
            try {
                $el = [System.Windows.Automation.AutomationElement]::FromHandle($Process.MainWindowHandle)
                if ($null -ne $el) {
                    $script:LastSuccessfulUiaOp = "FromHandle(0x$($Process.MainWindowHandle.ToInt64().ToString('X')))"
                    return $el
                }
            }
            catch { }
        }
        Start-Sleep -Milliseconds 250
    }
    return $null
}

function Find-ByAutomationId {
    param([System.Diagnostics.Process]$Process, $rootRef, [string]$id, [int]$timeoutSec = 12)
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    $deadline = (Get-Date).AddSeconds($timeoutSec)
    $lastErr = $null
    while ((Get-Date) -lt $deadline) {
        $Process.Refresh()
        if ($Process.HasExited) {
            throw "ProcessExited(PID=$($Process.Id), ExitCode=$($Process.ExitCode), AutomationId=$id, LastOp=$($script:LastSuccessfulUiaOp))"
        }
        if (-not $Process.Responding) {
            throw "ProcessUnresponsive(PID=$($Process.Id), HWND=0x$($Process.MainWindowHandle.ToInt64().ToString('X')), Title='$($Process.MainWindowTitle)', AutomationId=$id, LastOp=$($script:LastSuccessfulUiaOp))"
        }
        try {
            $scopeRoot = $rootRef.Value
            if ($null -eq $scopeRoot -and $Process.MainWindowHandle -ne [IntPtr]::Zero) {
                $scopeRoot = [System.Windows.Automation.AutomationElement]::FromHandle($Process.MainWindowHandle)
                $rootRef.Value = $scopeRoot
            }
            if ($null -ne $scopeRoot) {
                $el = $scopeRoot.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
                if ($null -ne $el) {
                    $script:LastSuccessfulUiaOp = "FindByAutomationId:$id"
                    return $el
                }
            }
        }
        catch {
            $lastErr = $_.Exception
            $hr = if ($lastErr.HResult) { "0x$($lastErr.HResult.ToString('X8'))" } else { "Unknown" }
            if ($Process.MainWindowHandle -ne [IntPtr]::Zero) {
                try { $rootRef.Value = [System.Windows.Automation.AutomationElement]::FromHandle($Process.MainWindowHandle) } catch { }
            }
            if ((Get-Date) -ge $deadline) {
                throw "UiaQueryError(PID=$($Process.Id), HWND=0x$($Process.MainWindowHandle.ToInt64().ToString('X')), Responding=$($Process.Responding), Title='$($Process.MainWindowTitle)', AutomationId=$id, LastOp=$($script:LastSuccessfulUiaOp), HResult=$hr, Message=$($lastErr.Message))"
            }
        }
        Start-Sleep -Milliseconds 250
    }
    $hrFinal = if ($lastErr -and $lastErr.HResult) { "0x$($lastErr.HResult.ToString('X8'))" } else { "None" }
    throw "ElementNotFound(PID=$($Process.Id), HWND=0x$($Process.MainWindowHandle.ToInt64().ToString('X')), Responding=$($Process.Responding), Title='$($Process.MainWindowTitle)', AutomationId=$id, LastOp=$($script:LastSuccessfulUiaOp), LastHResult=$hrFinal)"
}

function Invoke-UiElement {
    param($el, [string]$name)
    if ($null -eq $el) { throw "UI element '$name' not found." }
    $invokePat = $null
    if ($el.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$invokePat)) {
        $invokePat.Invoke()
        return
    }
    $selPat = $null
    if ($el.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$selPat)) {
        $selPat.Select()
        return
    }
    $togPat = $null
    if ($el.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$togPat)) {
        $togPat.Toggle()
        return
    }
    throw "UI element '$name' does not support InvokePattern, SelectionItemPattern, or TogglePattern."
}

function Get-UiText {
    param($el)
    if ($null -eq $el) { return "" }
    $name = $el.Current.Name
    if (-not [string]::IsNullOrWhiteSpace($name)) { return $name }
    return ""
}

# Stop any pre-existing instances cleanly
Get-Process -Name "MotionLockStudio" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500

$settingsPath = Join-Path $env:LOCALAPPDATA "MotionLockStudio\settings.json"
if (Test-Path $settingsPath) {
    $cfg = Get-Content $settingsPath -Raw | ConvertFrom-Json
    $cfg.VideoPath = $VideoPath
    $cfg.AllowDesktopFallback = $false
    $cfg | ConvertTo-Json -Depth 10 | Set-Content -Path $settingsPath -Encoding UTF8
}

$originalWallpaper = (Get-ItemProperty -Path "HKCU:\Control Panel\Desktop" -Name WallPaper).WallPaper
$results = New-Object System.Collections.Generic.List[object]

function Record-Step {
    param([string]$Name, [bool]$Passed, [string]$Details, $Evidence = $null)
    $results.Add([ordered]@{
        Step     = $Name
        Status   = if ($Passed) { "PASS" } else { "FAIL" }
        Details  = $Details
        Evidence = $Evidence
    })
}

$proc = Start-Process -FilePath $ExePath -PassThru
$mainWin = Get-ProcessScopedMainWindow -Process $proc -TimeoutSec 25

if ($null -eq $mainWin) {
    $ev = Capture-FailureEvidence "LaunchMainWindow"
    Record-Step "LaunchMainWindow" $false "Main window did not appear within 25s (PID=$($proc.Id))." $ev
    Write-QaOutput ([ordered]@{
        VerificationStatus = "FAIL"
        DesktopSession     = $sessionName
        IsWinSta0Default   = $true
        Steps              = $results
    })
    exit 1
}

Record-Step "LaunchMainWindow" $true "MainWindow detected (PID=$($proc.Id), Name=$($mainWin.Current.Name))."

try {
    # Diagnostics check
    $navDiag = Find-ByAutomationId $proc ([ref]$mainWin) "NavDiagnostics"
    Invoke-UiElement $navDiag "NavDiagnostics"
    $script:LastSuccessfulUiaOp = "Invoke:NavDiagnostics"
    $runDiag = Find-ByAutomationId $proc ([ref]$mainWin) "RunDiagnosticsBtn"
    Invoke-UiElement $runDiag "RunDiagnosticsBtn"
    $script:LastSuccessfulUiaOp = "Invoke:RunDiagnosticsBtn"
    Start-Sleep -Seconds 3
    $diagTextEl = Find-ByAutomationId $proc ([ref]$mainWin) "DiagOverallText"
    $diagText = Get-UiText $diagTextEl
    Record-Step "DiagnosticsPanel" (-not [string]::IsNullOrWhiteSpace($diagText)) "DiagOverallText='$diagText'"

    # Navigate to Desktop tab
    $navDesktop = Find-ByAutomationId $proc ([ref]$mainWin) "NavDesktop"
    Invoke-UiElement $navDesktop "NavDesktop"
    $script:LastSuccessfulUiaOp = "Invoke:NavDesktop"
    Start-Sleep -Milliseconds 500

    for ($iter = 1; $iter -le $Iterations; $iter++) {
        $setBtn = Find-ByAutomationId $proc ([ref]$mainWin) "SetDesktopBtn"
        Invoke-UiElement $setBtn "SetDesktopBtn"
        $script:LastSuccessfulUiaOp = "Invoke:SetDesktopBtn(Iter$iter)"

        # Wait up to 30s for playback & WorkerW attachment
        $attachedWorkerW = $false
        $statusText = ""
        $waitEnd = (Get-Date).AddSeconds(30)
        while ((Get-Date) -lt $waitEnd) {
            $statusEl = Find-ByAutomationId $proc ([ref]$mainWin) "DesktopPlaybackStatusText" 2
            $statusText = Get-UiText $statusEl
            $wins = [WinStaProbe]::FindProcessPlaybackWindows($proc.Id)
            $workerWMatch = $wins | Where-Object { $_ -match 'Parent=0x[1-9A-Fa-f].*\(WorkerW\)' }
            if ($workerWMatch -and $statusText -match 'Playing|Paused') {
                $attachedWorkerW = $true
                break
            }
            Start-Sleep -Milliseconds 500
        }
        $ev = if (-not $attachedWorkerW) { Capture-FailureEvidence "Apply4kAv1_Iter$iter" } else { $null }
        Record-Step "Apply4kAv1_WorkerW_Iter$iter" $attachedWorkerW "Status='$statusText'" $ev

        # Pause
        $pauseBtn = Find-ByAutomationId $proc ([ref]$mainWin) "DesktopPauseBtn"
        Invoke-UiElement $pauseBtn "DesktopPauseBtn"
        $script:LastSuccessfulUiaOp = "Invoke:DesktopPauseBtn(Pause_Iter$iter)"
        Start-Sleep -Seconds 2
        $pauseStatus = Get-UiText (Find-ByAutomationId $proc ([ref]$mainWin) "DesktopPlaybackStatusText" 2)
        $pausedOk = $pauseStatus -match 'Paused'
        $ev = if (-not $pausedOk) { Capture-FailureEvidence "Pause_Iter$iter" } else { $null }
        Record-Step "Pause_Iter$iter" $pausedOk "Status='$pauseStatus'" $ev

        # Resume
        Invoke-UiElement $pauseBtn "DesktopPauseBtn"
        $script:LastSuccessfulUiaOp = "Invoke:DesktopPauseBtn(Resume_Iter$iter)"
        Start-Sleep -Seconds 2
        $resumeStatus = Get-UiText (Find-ByAutomationId $proc ([ref]$mainWin) "DesktopPlaybackStatusText" 2)
        $resumedOk = $resumeStatus -match 'Playing'
        $ev = if (-not $resumedOk) { Capture-FailureEvidence "Resume_Iter$iter" } else { $null }
        Record-Step "Resume_Iter$iter" $resumedOk "Status='$resumeStatus'" $ev

        # Stop Wallpaper
        $stopBtn = Find-ByAutomationId $proc ([ref]$mainWin) "DesktopStopBtn"
        Invoke-UiElement $stopBtn "DesktopStopBtn"
        $script:LastSuccessfulUiaOp = "Invoke:DesktopStopBtn(Iter$iter)"
        Start-Sleep -Seconds 2
        $winsAfterStop = [WinStaProbe]::FindProcessPlaybackWindows($proc.Id)
        $stillWorkerW = $winsAfterStop | Where-Object { $_ -match '\(WorkerW\)' }
        $stopOk = ($null -eq $stillWorkerW -or $stillWorkerW.Count -eq 0)
        $ev = if (-not $stopOk) { Capture-FailureEvidence "Stop_Iter$iter" } else { $null }
        Record-Step "StopWallpaper_Iter$iter" $stopOk "WorkerWChildrenAfterStop=$(@($stillWorkerW).Count)" $ev
    }

    # Start again, test Restore Previous Wallpaper
    Invoke-UiElement (Find-ByAutomationId $proc ([ref]$mainWin) "SetDesktopBtn") "SetDesktopBtn"
    Start-Sleep -Seconds 4
    Invoke-UiElement (Find-ByAutomationId $proc ([ref]$mainWin) "RestorePreviousWallpaperBtn") "RestorePreviousWallpaperBtn"
    $script:LastSuccessfulUiaOp = "Invoke:RestorePreviousWallpaperBtn"
    Start-Sleep -Seconds 2
    $restoredWallpaper = (Get-ItemProperty -Path "HKCU:\Control Panel\Desktop" -Name WallPaper).WallPaper
    $restoreOk = $restoredWallpaper -eq $originalWallpaper
    $ev = if (-not $restoreOk) { Capture-FailureEvidence "RestorePreviousWallpaper" } else { $null }
    Record-Step "RestorePreviousWallpaper" $restoreOk "Restored='$restoredWallpaper', Expected='$originalWallpaper'" $ev

    # Start again, test Emergency Stop
    Invoke-UiElement (Find-ByAutomationId $proc ([ref]$mainWin) "SetDesktopBtn") "SetDesktopBtn"
    Start-Sleep -Seconds 4
    Invoke-UiElement (Find-ByAutomationId $proc ([ref]$mainWin) "EmergencyStopBtn") "EmergencyStopBtn"
    $script:LastSuccessfulUiaOp = "Invoke:EmergencyStopBtn"
    Start-Sleep -Seconds 2
    $winsAfterEmerg = [WinStaProbe]::FindProcessPlaybackWindows($proc.Id)
    $emergWorkerW = $winsAfterEmerg | Where-Object { $_ -match '\(WorkerW\)' }
    $emergOk = (@($emergWorkerW).Count -eq 0)
    $ev = if (-not $emergOk) { Capture-FailureEvidence "EmergencyStop" } else { $null }
    Record-Step "EmergencyStop" $emergOk "WorkerWChildrenAfterEmergencyStop=$(@($emergWorkerW).Count)" $ev

    # Start again, test Explorer restart recovery
    Invoke-UiElement (Find-ByAutomationId $proc ([ref]$mainWin) "SetDesktopBtn") "SetDesktopBtn"
    Start-Sleep -Seconds 4
    Stop-Process -Name "explorer" -Force -ErrorAction SilentlyContinue
    $expDeadline = (Get-Date).AddSeconds(12)
    $explorerRunning = $false
    while ((Get-Date) -lt $expDeadline) {
        $exp = Get-Process -Name "explorer" -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
        if ($null -ne $exp) { $explorerRunning = $true; break }
        Start-Sleep -Milliseconds 500
    }
    $appStillAlive = -not $proc.HasExited
    Record-Step "ExplorerRestartRecovery" ($explorerRunning -and $appStillAlive) "ExplorerRunning=$explorerRunning, AppAlive=$appStillAlive"

    # Re-acquire mainWin handle after Explorer restart and exit while wallpaper active
    $mainWin = Get-ProcessScopedMainWindow -Process $proc -TimeoutSec 10
    Invoke-UiElement (Find-ByAutomationId $proc ([ref]$mainWin) "ExitAppBtn") "ExitAppBtn"
    $script:LastSuccessfulUiaOp = "Invoke:ExitAppBtn"
    $exited = $proc.WaitForExit(15000)
    $remainingList = @(Get-CimInstance Win32_Process -Filter "Name LIKE '%MotionLock%'" -ErrorAction SilentlyContinue | ForEach-Object {
        $pObj = Get-Process -Id $_.ProcessId -ErrorAction SilentlyContinue
        [ordered]@{
            ProcessId        = $_.ProcessId
            ParentProcessId  = $_.ParentProcessId
            ExecutablePath   = $_.ExecutablePath
            CommandLine      = $_.CommandLine
            MainWindowHandle = if ($pObj) { "0x$($pObj.MainWindowHandle.ToInt64().ToString('X'))" } else { "N/A" }
            Responding       = if ($pObj) { $pObj.Responding } else { $false }
            StartTime        = if ($pObj) { $pObj.StartTime.ToString("o") } else { "N/A" }
        }
    })
    $remainingProcs = $remainingList.Count
    $exitOk = $exited -and ($remainingProcs -eq 0)
    $ev = if (-not $exitOk) {
        $cap = Capture-FailureEvidence "ExitWhileActive"
        [ordered]@{
            Screenshot         = $cap.Screenshot
            LogTail            = $cap.LogTail
            RemainingProcesses = $remainingList
        }
    } else { $null }
    Record-Step "ExitWhileActive" $exitOk "Exited=$exited, RemainingProcesses=$remainingProcs" $ev
}
catch {
    $ev = Capture-FailureEvidence "UiaUnhandledException"
    Record-Step "UiaExecutionError" $false $_.Exception.Message $ev
}
finally {
    if ($null -ne $proc -and -not $proc.HasExited) {
        $proc.Kill()
    }
}

$failedCount = @($results | Where-Object { $_.Status -ne "PASS" }).Count
$finalPayload = [ordered]@{
    VerificationStatus  = if ($failedCount -eq 0) { "PASS" } else { "FAIL" }
    DesktopSession      = $sessionName
    IsWinSta0Default    = $true
    ExePath             = $ExePath
    VideoPath           = $VideoPath
    IterationsRequested = $Iterations
    PassedSteps         = @($results | Where-Object { $_.Status -eq "PASS" }).Count
    FailedSteps         = $failedCount
    Steps               = $results
}

Write-QaOutput $finalPayload
if ($failedCount -gt 0) { exit 1 }
exit 0
