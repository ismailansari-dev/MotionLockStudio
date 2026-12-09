param(
    [Parameter(Mandatory = $false)]
    [string]$VideoPath = "C:\wallpaper\4k Red Bull 2026 RB22 Live Wallpaper _ With Download Link 4k _ F1 _ Max Verstappen _ 3840x2160 UHD_2160p.mp4",
    [int]$DurationSeconds = 60,
    [ValidateSet("Auto", "Quality", "Balanced", "PowerSaver", "Manual")]
    [string]$Profile = "Auto",
    [string]$OutputJson = ""
)

$ErrorActionPreference = "Stop"
if (-not (Test-Path $VideoPath)) {
    $errPayload = [ordered]@{
        TimestampUtc       = (Get-Date).ToUniversalTime().ToString("o")
        VerificationStatus = "Failed_InvalidInput"
        VideoPath          = $VideoPath
        Blocker            = "Video file not found (read-only check): $VideoPath"
    }
    if (-not [string]::IsNullOrWhiteSpace($OutputJson)) {
        $outDir = Split-Path -Parent $OutputJson
        if (-not [string]::IsNullOrWhiteSpace($outDir) -and -not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir -Force | Out-Null }
        $errPayload | ConvertTo-Json -Depth 4 | Set-Content -Path $OutputJson -Encoding UTF8
    }
    $errPayload | Format-List
    exit 2
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$exePath = Join-Path $repoRoot "MotionLockStudio\bin\Release\net10.0-windows10.0.19041.0\MotionLockStudio.exe"
if (-not (Test-Path $exePath)) {
    throw "Release binary not found. Build MotionLockStudio.sln in Release first."
}

Add-Type @"
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class SessionProbe {
    [DllImport("user32.dll")] public static extern IntPtr GetProcessWindowStation();
    [DllImport("user32.dll")] public static extern IntPtr GetThreadDesktop(int dwThreadId);
    [DllImport("kernel32.dll")] public static extern int GetCurrentThreadId();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool GetUserObjectInformation(IntPtr hObj, int nIndex, StringBuilder pvInfo, int nLength, out int lpnLengthNeeded);
    public static string GetObjName(IntPtr h) {
        var sb = new StringBuilder(256);
        int needed = 0;
        GetUserObjectInformation(h, 2, sb, sb.Capacity, out needed);
        return sb.ToString();
    }
}
"@

$winsta = [SessionProbe]::GetObjName([SessionProbe]::GetProcessWindowStation())
$desk = [SessionProbe]::GetObjName([SessionProbe]::GetThreadDesktop([SessionProbe]::GetCurrentThreadId()))
$sessionStr = "$winsta\$desk"
$isPhysical = ($winsta -eq "WinSta0" -and $desk -eq "Default")

Write-Host "=== MotionLock Studio Desktop Benchmark ==="
Write-Host "Session   : $sessionStr (IsPhysicalWinSta0Default=$isPhysical)"
Write-Host "Duration  : $DurationSeconds s | Profile: $Profile"
Write-Host "Video     : $([System.IO.Path]::GetFileName($VideoPath)) (read-only, untouched)"

if (-not $isPhysical) {
    Write-Warning "Current session is '$sessionStr', NOT physical 'WinSta0\Default'. Results MUST NOT be treated as physical WorkerW validation."
    $blocked = [ordered]@{
        TimestampUtc          = (Get-Date).ToUniversalTime().ToString("o")
        DesktopSession        = $sessionStr
        IsPhysicalInteractive = $false
        VerificationStatus    = "Blocked_NotPhysicalOrNoWorkerW"
        ActiveHostMode        = "None"
        DesktopParentVerified = $false
        Blocker               = "Current session '$sessionStr' is not physical 'WinSta0\Default'."
    }
    $blocked | Format-List
    if (-not [string]::IsNullOrWhiteSpace($OutputJson)) {
        $outDir = Split-Path -Parent $OutputJson
        if (-not [string]::IsNullOrWhiteSpace($outDir) -and -not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir -Force | Out-Null }
        $blocked | ConvertTo-Json -Depth 4 | Set-Content -Path $OutputJson -Encoding UTF8
    }
    exit 3
}

$vlcMetricsPath = Join-Path $env:TEMP "motionlock_vlc_bench_$([Guid]::NewGuid().ToString('N').Substring(0,8)).json"
$argList = @(
    "--benchmark", "`"$VideoPath`"",
    "--duration", $DurationSeconds,
    "--profile", $Profile,
    "--out", "`"$vlcMetricsPath`""
)

$swTotal = [System.Diagnostics.Stopwatch]::StartNew()
$proc = Start-Process -FilePath $exePath -ArgumentList $argList -PassThru

$samples = New-Object System.Collections.Generic.List[object]
$gpuAvailable = $true
try { Get-Counter '\GPU Engine(*)\Utilization Percentage' -ErrorAction Stop | Out-Null } catch { $gpuAvailable = $false }

Start-Sleep -Seconds 1
while (-not $proc.HasExited) {
    $proc.Refresh()
    if ($proc.HasExited) { break }
    $gpuPct = $null
    if ($gpuAvailable) {
        try {
            $c = Get-Counter '\GPU Engine(*)\Utilization Percentage' -ErrorAction SilentlyContinue
            if ($c) {
                $gpuPct = [math]::Round(($c.CounterSamples | Measure-Object -Property CookedValue -Sum).Sum, 2)
            }
        } catch { }
    }
    $samples.Add([pscustomobject]@{
        TimestampUtc = (Get-Date).ToUniversalTime().ToString("o")
        WorkingSetMb = [math]::Round($proc.WorkingSet64 / 1MB, 2)
        Handles      = $proc.HandleCount
        CpuSeconds   = [math]::Round($proc.TotalProcessorTime.TotalSeconds, 3)
        GpuUtilPct   = $gpuPct
    })
    Start-Sleep -Seconds 2
}
$swTotal.Stop()

$vlcMetrics = $null
if (Test-Path $vlcMetricsPath) {
    $vlcMetrics = Get-Content $vlcMetricsPath -Raw | ConvertFrom-Json
    Remove-Item $vlcMetricsPath -Force -ErrorAction SilentlyContinue
}

if ($proc.ExitCode -eq 3 -or ($vlcMetrics -and $vlcMetrics.VerificationStatus -eq "Blocked_NotPhysicalOrNoWorkerW")) {
    Write-Warning "Benchmark stopped: $($vlcMetrics.Blocker)"
    $vlcMetrics | Format-List
    if (-not [string]::IsNullOrWhiteSpace($OutputJson) -and $vlcMetrics) {
        $vlcMetrics | ConvertTo-Json -Depth 4 | Set-Content -Path $OutputJson -Encoding UTF8
    }
    exit 3
}

$avgWs = if ($samples.Count -gt 0) { [math]::Round(($samples | Measure-Object -Property WorkingSetMb -Average).Average, 2) } elseif ($vlcMetrics -and $null -ne $vlcMetrics.ProcessWorkingSetMb) { $vlcMetrics.ProcessWorkingSetMb } else { $null }
$maxWs = if ($samples.Count -gt 0) { [math]::Round(($samples | Measure-Object -Property WorkingSetMb -Maximum).Maximum, 2) } elseif ($vlcMetrics -and $null -ne $vlcMetrics.ProcessWorkingSetMb) { $vlcMetrics.ProcessWorkingSetMb } else { $null }
$cpuDelta = if ($samples.Count -ge 2) { [math]::Round($samples[-1].CpuSeconds - $samples[0].CpuSeconds, 3) } elseif ($vlcMetrics -and $null -ne $vlcMetrics.ProcessCpuSeconds) { $vlcMetrics.ProcessCpuSeconds } else { $null }

$handleStatus = "NotAvailable"
$handleStart = $null
$handleEnd = $null
$handleDelta = $null
if ($samples.Count -ge 2) {
    $handleStart = $samples[0].Handles
    $handleEnd = $samples[-1].Handles
    $handleDelta = $handleEnd - $handleStart
    $handleStatus = "Measured"
} elseif ($vlcMetrics -and $null -ne $vlcMetrics.ProcessHandleCountStart -and $null -ne $vlcMetrics.ProcessHandleCountEnd) {
    $handleStart = $vlcMetrics.ProcessHandleCountStart
    $handleEnd = $vlcMetrics.ProcessHandleCountEnd
    $handleDelta = $vlcMetrics.ProcessHandleDelta
    $handleStatus = "Measured"
} elseif ($samples.Count -eq 1) {
    $handleStart = $samples[0].Handles
    $handleStatus = "ProcessExitedBeforeSample"
} else {
    $handleStatus = "ProcessExitedBeforeSample"
}
$avgGpu = $null
$gpuVals = $samples | Where-Object { $null -ne $_.GpuUtilPct } | Select-Object -ExpandProperty GpuUtilPct
if ($gpuVals) {
    $avgGpu = [math]::Round(($gpuVals | Measure-Object -Average).Average, 2)
}

$summary = [pscustomobject]@{
    TimestampUtc              = (Get-Date).ToUniversalTime().ToString("o")
    DesktopSession            = $sessionStr
    IsPhysicalInteractive     = $isPhysical
    VerificationStatus        = if ($vlcMetrics) { $vlcMetrics.VerificationStatus } else { "NonPhysicalSession_Inconclusive" }
    ActiveHostMode            = if ($vlcMetrics) { $vlcMetrics.ActiveHostMode } else { "Unavailable" }
    DesktopParentVerified     = if ($vlcMetrics) { $vlcMetrics.DesktopParentVerified } else { $false }
    Profile                   = $Profile
    DurationSeconds           = $DurationSeconds
    TotalRunMs                = $swTotal.ElapsedMilliseconds
    VlcInitMs                 = if ($vlcMetrics -and $null -ne $vlcMetrics.VlcInitMs) { $vlcMetrics.VlcInitMs } else { "N/A (not initialized)" }
    FirstFrameLatencyMs       = if ($vlcMetrics -and $null -ne $vlcMetrics.FirstFrameLatencyMs) { $vlcMetrics.FirstFrameLatencyMs } else { "N/A (not played)" }
    PlaybackStartupMs         = if ($vlcMetrics) { $vlcMetrics.PlaybackStartupMs } else { "Unavailable" }
    LastRecoveryLatencyMs     = if ($vlcMetrics -and $null -ne $vlcMetrics.LastRecoveryLatencyMs) { $vlcMetrics.LastRecoveryLatencyMs } else { "N/A (0 recovery events)" }
    PlaybackState             = if ($vlcMetrics) { $vlcMetrics.PlaybackState } else { "Unavailable" }
    UseHardwareDecode         = if ($vlcMetrics) { $vlcMetrics.UseHardwareDecode } else { "Unavailable" }
    HardwareDecodeRuntimeState = if ($vlcMetrics) { $vlcMetrics.HardwareDecodeRuntimeState } else { "Unknown" }
    SelectedDecoderName       = if ($vlcMetrics) { $vlcMetrics.SelectedDecoderName } else { "Unknown" }
    SelectedVoutName          = if ($vlcMetrics) { $vlcMetrics.SelectedVoutName } else { "Unknown" }
    HardwareDecodingConfirmed = if ($vlcMetrics) { $vlcMetrics.HardwareDecodingConfirmedAtRuntime } else { $false }
    ActiveMediaOptions        = if ($vlcMetrics) { ($vlcMetrics.ActiveMediaOptions -join " ") } else { "Unavailable" }
    DecodedVideoFrames        = if ($vlcMetrics) { $vlcMetrics.DecodedVideoFrames } else { "Unavailable" }
    DisplayedPictures         = if ($vlcMetrics) { $vlcMetrics.DisplayedPictures } else { "Unavailable" }
    LostPictures              = if ($vlcMetrics) { $vlcMetrics.LostPictures } else { "Unavailable" }
    AvgDecodedFps             = if ($vlcMetrics) { $vlcMetrics.AvgDecodedFps } else { "Unavailable" }
    MinDecodedFps             = if ($vlcMetrics) { $vlcMetrics.MinDecodedFps } else { "Unavailable" }
    MaxDecodedFps             = if ($vlcMetrics) { $vlcMetrics.MaxDecodedFps } else { "Unavailable" }
    AvgDisplayedFps           = if ($vlcMetrics) { $vlcMetrics.AvgDisplayedFps } else { "Unavailable" }
    MinDisplayedFps           = if ($vlcMetrics) { $vlcMetrics.MinDisplayedFps } else { "Unavailable" }
    MaxDisplayedFps           = if ($vlcMetrics) { $vlcMetrics.MaxDisplayedFps } else { "Unavailable" }
    AvgFrameIntervalMs        = if ($vlcMetrics) { $vlcMetrics.AvgFrameIntervalMs } else { "Unavailable" }
    P95FrameIntervalMs        = if ($vlcMetrics) { $vlcMetrics.P95FrameIntervalMs } else { "Unavailable" }
    FrameLossPercent          = if ($vlcMetrics) { $vlcMetrics.FrameLossPercent } else { "Unavailable" }
    DesktopCompositionFps     = if ($vlcMetrics) { $vlcMetrics.DesktopCompositionFps } else { "Unavailable" }
    AvgWorkingSetMb           = $avgWs
    MaxWorkingSetMb           = $maxWs
    CpuSecondsDelta           = $cpuDelta
    HandleCountStatus         = $handleStatus
    HandleCountStart          = $handleStart
    HandleCountEnd            = $handleEnd
    HandleDelta               = $handleDelta
    GpuCountersAvailable      = $gpuAvailable
    AvgGpuEngineUtilPct       = if ($null -ne $avgGpu) { $avgGpu } else { "Unavailable" }
    SampleCount               = $samples.Count
}

$summary | Format-List
if (-not [string]::IsNullOrWhiteSpace($OutputJson)) {
    $summary | ConvertTo-Json -Depth 4 | Set-Content -Path $OutputJson -Encoding UTF8
    Write-Host "Saved benchmark JSON: $OutputJson"
}
