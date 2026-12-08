param(
    [Parameter(Mandatory = $false)]
    [string]$ExePath = "$env:LOCALAPPDATA\Programs\MotionLockStudio\MotionLockStudio.exe",

    [Parameter(Mandatory = $false)]
    [string]$VideoAPath = "C:\wallpaper\4k Red Bull 2026 RB22 Live Wallpaper _ With Download Link 4k _ F1 _ Max Verstappen _ 3840x2160 UHD_2160p.mp4",

    [Parameter(Mandatory = $false)]
    [string]$VideoBPath = "C:\wallpaper\4k Red Bull 2026 RB22 Live Wallpaper _ With Download Link 4k _ F1 _ Max Verstappen _ 3840x2160 UHD_2160p.mp4",

    [int]$DurationSeconds = 600,

    [string]$OutputJson = ""
)

$ErrorActionPreference = "Stop"

if (-not (Test-Path $ExePath)) {
    throw "MotionLockStudio executable not found at: $ExePath"
}
if (-not (Test-Path $VideoAPath)) {
    throw "VideoA not found at: $VideoAPath"
}
if ([string]::IsNullOrWhiteSpace($VideoBPath) -or -not (Test-Path $VideoBPath)) {
    $VideoBPath = $VideoAPath
}

$tmpJson = Join-Path $env:TEMP ("motionlock_stability_{0}.json" -f [Guid]::NewGuid().ToString("N"))
if (Test-Path $tmpJson) { Remove-Item $tmpJson -Force }

$argList = @(
    "--stability-test",
    "--video-a", "`"$VideoAPath`"",
    "--video-b", "`"$VideoBPath`"",
    "--duration", $DurationSeconds,
    "--out", "`"$tmpJson`""
)

$proc = Start-Process -FilePath $ExePath -ArgumentList $argList -PassThru

$cpuSamples = New-Object System.Collections.Generic.List[double]
$wsSamplesMb = New-Object System.Collections.Generic.List[double]
$pbSamplesMb = New-Object System.Collections.Generic.List[double]
$handleSamples = New-Object System.Collections.Generic.List[int]
$gdiSamples = New-Object System.Collections.Generic.List[int]

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class GdiProbe {
    [DllImport("user32.dll")]
    public static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);
}
"@ -ErrorAction SilentlyContinue | Out-Null

$lastCpu = $null
$lastTime = $null

while (-not $proc.HasExited) {
    Start-Sleep -Seconds 2
    try {
        $proc.Refresh()
        if ($proc.HasExited) { break }
        $now = Get-Date
        $cpu = $proc.TotalProcessorTime.TotalSeconds
        if ($null -ne $lastCpu -and $null -ne $lastTime) {
            $dt = ($now - $lastTime).TotalSeconds
            if ($dt -gt 0.5) {
                $cpuPct = [Math]::Round((($cpu - $lastCpu) / ($dt * [Environment]::ProcessorCount)) * 100.0, 2)
                $cpuSamples.Add($cpuPct)
            }
        }
        $lastCpu = $cpu
        $lastTime = $now
        $wsSamplesMb.Add([Math]::Round($proc.WorkingSet64 / 1MB, 2))
        $pbSamplesMb.Add([Math]::Round($proc.PrivateMemorySize64 / 1MB, 2))
        $handleSamples.Add($proc.HandleCount)
        $gdi = [GdiProbe]::GetGuiResources($proc.Handle, 0)
        $gdiSamples.Add([int]$gdi)
    }
    catch {
        break
    }
}

$proc.WaitForExit()
$exitCode = $proc.ExitCode

$appResult = $null
if (Test-Path $tmpJson) {
    try {
        $appResult = Get-Content -Path $tmpJson -Raw | ConvertFrom-Json
    }
    catch {
        $appResult = $null
    }
    Remove-Item $tmpJson -Force -ErrorAction SilentlyContinue
}

function Get-StatRange {
    param($list, [string]$reasonIfEmpty = "N/A (process exited before sample)")
    if ($null -eq $list -or $list.Count -eq 0) {
        return [pscustomobject]@{ Start = $reasonIfEmpty; End = $reasonIfEmpty; Peak = $reasonIfEmpty; Avg = $reasonIfEmpty }
    }
    $avg = [Math]::Round((($list | Measure-Object -Average).Average), 2)
    $peak = [Math]::Round((($list | Measure-Object -Maximum).Maximum), 2)
    return [pscustomobject]@{
        Start = $list[0]
        End   = $list[$list.Count - 1]
        Peak  = $peak
        Avg   = $avg
    }
}

function Get-FieldOrNA {
    param($obj, [string]$propName, [string]$naReason)
    if ($null -eq $obj) { return "N/A ($naReason)" }
    $prop = $obj.PSObject.Properties[$propName]
    if ($null -eq $prop -or $null -eq $prop.Value -or ([string]::IsNullOrWhiteSpace("$($prop.Value)"))) {
        return "N/A ($naReason)"
    }
    return $prop.Value
}

$wsStats = Get-StatRange $wsSamplesMb
$pbStats = Get-StatRange $pbSamplesMb
$handleStats = Get-StatRange $handleSamples
$gdiStats = Get-StatRange $gdiSamples
$cpuStats = Get-StatRange $cpuSamples

$naReason = if ($null -eq $appResult) {
    "MotionLockStudio --stability-test exited with ExitCode=$exitCode without writing result JSON"
} elseif ($appResult.VerificationStatus -like "Blocked*") {
    "$($appResult.Blocker)"
} else {
    "metric not reported by stability harness"
}

$verificationStatus = if ($null -eq $appResult) {
    "Failed_NoResultJson (ExitCode=$exitCode)"
} else {
    Get-FieldOrNA $appResult "VerificationStatus" $naReason
}

$logDir = Join-Path $env:LOCALAPPDATA "MotionLockStudio\logs"
$latestLogTail = @()
if (Test-Path $logDir) {
    $latestLog = Get-ChildItem -Path $logDir -Filter "app_*.log" -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($null -ne $latestLog) {
        $latestLogTail = @(Get-Content -Path $latestLog.FullName -Tail 20 -ErrorAction SilentlyContinue)
    }
}

$summary = [ordered]@{
    VerificationStatus           = $verificationStatus
    ExitCode                     = $exitCode
    DesktopSession               = Get-FieldOrNA $appResult "DesktopSession" $naReason
    IsPhysicalWinSta0Default     = Get-FieldOrNA $appResult "IsPhysicalWinSta0Default" $naReason
    ActiveHostMode               = Get-FieldOrNA $appResult "ActiveHostMode" $naReason
    DesktopParentVerified        = Get-FieldOrNA $appResult "DesktopParentVerified" $naReason
    DurationSeconds              = Get-FieldOrNA $appResult "DurationSeconds" $naReason
    ElapsedSeconds               = Get-FieldOrNA $appResult "ElapsedSeconds" $naReason
    PauseResumeCycles            = Get-FieldOrNA $appResult "PauseResumeCycles" $naReason
    MediaSwitches                = Get-FieldOrNA $appResult "MediaSwitches" $naReason
    StopRestartCycles            = Get-FieldOrNA $appResult "StopRestartCycles" $naReason
    MinimizeRestoreCycles        = Get-FieldOrNA $appResult "MinimizeRestoreCycles" $naReason
    TotalDecodedFrames           = Get-FieldOrNA $appResult "TotalDecodedFrames" $naReason
    TotalDisplayedPictures       = Get-FieldOrNA $appResult "TotalDisplayedPictures" $naReason
    TotalLostPictures            = Get-FieldOrNA $appResult "TotalLostPictures" $naReason
    HardwareDecodeRuntimeState   = Get-FieldOrNA $appResult "HardwareDecodeRuntimeState" $naReason
    SelectedDecoderName          = Get-FieldOrNA $appResult "SelectedDecoderName" $naReason
    SelectedVoutName             = Get-FieldOrNA $appResult "SelectedVoutName" $naReason
    CpuAvgPercent                = $cpuStats.Avg
    CpuPeakPercent               = $cpuStats.Peak
    WorkingSetStartMb            = $wsStats.Start
    WorkingSetEndMb              = $wsStats.End
    WorkingSetPeakMb             = $wsStats.Peak
    PrivateBytesStartMb          = $pbStats.Start
    PrivateBytesEndMb            = $pbStats.End
    PrivateBytesPeakMb           = $pbStats.Peak
    HandlesStart                 = $handleStats.Start
    HandlesEnd                   = $handleStats.End
    HandlesPeak                  = $handleStats.Peak
    GdiObjectsStart              = $gdiStats.Start
    GdiObjectsEnd                = $gdiStats.End
    GdiObjectsPeak               = $gdiStats.Peak
    Blocker                      = Get-FieldOrNA $appResult "Blocker" $naReason
    Errors                       = if ($null -ne $appResult -and $null -ne $appResult.Errors) { $appResult.Errors } else { @($naReason) }
    RecentLogTail                = $latestLogTail
}

$summary | Format-List
if (-not [string]::IsNullOrWhiteSpace($OutputJson)) {
    $outDir = Split-Path -Parent $OutputJson
    if (-not [string]::IsNullOrWhiteSpace($outDir) -and -not (Test-Path $outDir)) {
        New-Item -ItemType Directory -Path $outDir -Force | Out-Null
    }
    $summary | ConvertTo-Json -Depth 5 | Set-Content -Path $OutputJson -Encoding UTF8
}

if ($verificationStatus -ne "Physical_Measured") {
    exit ([Math]::Max(1, $exitCode))
}
exit 0
