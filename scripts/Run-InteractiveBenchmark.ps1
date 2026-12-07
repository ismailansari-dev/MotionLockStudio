<#
.SYNOPSIS
Reproducible 60-second interactive desktop benchmark runner for MotionLock Studio's standalone XAML renderer.
Run this script inside an interactive physical Windows 11 desktop session.
#>
param(
    [Parameter(Mandatory = $true)]
    [string]$VideoPath,
    [int]$WarmupSeconds = 5,
    [int]$MeasureSeconds = 60,
    [string]$ExePath = ".\artifacts\publish\MotionLockStudio.exe"
)

if (-not (Test-Path $VideoPath)) { throw "Video not found: $VideoPath" }
if (-not (Test-Path $ExePath)) { throw "Executable not found: $ExePath" }

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class PhysBenchWin {
    [DllImport("user32.dll", CharSet=CharSet.Auto)] public static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
}
"@

# Verify physical interactive display composition
$interactive = $true
try {
    $b = New-Object System.Drawing.Bitmap(16, 16)
    $g = [System.Drawing.Graphics]::FromImage($b)
    $g.CopyFromScreen(0, 0, 0, 0, $b.Size)
    $g.Dispose(); $b.Dispose()
} catch {
    $interactive = $false
}

if (-not $interactive) {
    Write-Warning "Physical interactive display composition is unavailable in this session. Benchmark marked INCONCLUSIVE."
    exit 2
}

$settingsDir = "$env:LOCALAPPDATA\MotionLockStudio"
New-Item -ItemType Directory -Path $settingsDir -Force | Out-Null
@{
    VideoPath = (Resolve-Path $VideoPath).Path
    Muted = $true
    Loop = $true
    VideoStretchMode = "SmartFill"
    ExperimentalVideoLockEnabled = $false
} | ConvertTo-Json | Set-Content -Path "$settingsDir\settings.json" -Encoding UTF8

function Invoke-ProfileRun($label, $profileTag, $softwareMode) {
    $args = @("--renderer-harness")
    if ($softwareMode) { $args += "--software-render" }
    $p = Start-Process -FilePath $ExePath -ArgumentList $args -PassThru

    $title = "MotionLock Studio " + [char]0x2014 + " Standalone XAML Video Renderer Harness"
    $hwnd = [IntPtr]::Zero
    for ($i = 0; $i -lt 25; $i++) {
        Start-Sleep -Milliseconds 300
        $hwnd = [PhysBenchWin]::FindWindow([NullString]::Value, $title)
        if ($hwnd -ne [IntPtr]::Zero -and [PhysBenchWin]::IsWindowVisible($hwnd)) { break }
    }

    $root = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
    $startBtn = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, "Start H.264 Renderer")))
    $startBtn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

    for ($w = 0; $w -lt 30; $w++) {
        Start-Sleep -Seconds 1
        $telEl = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
            (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, "TelemetryText")))
        if ($telEl -ne $null -and $telEl.Current.Name -match "FPS:") { break }
    }

    Start-Sleep -Seconds $WarmupSeconds
    $p.Refresh()
    $cpuStart = $p.TotalProcessorTime.TotalSeconds
    Start-Sleep -Seconds $MeasureSeconds
    $p.Refresh()
    $cpuDelta = [Math]::Round($p.TotalProcessorTime.TotalSeconds - $cpuStart, 2)
    $ramMb = [Math]::Round($p.WorkingSet64 / 1MB, 1)

    $telEl = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, "TelemetryText")))
    $tel = if ($telEl -ne $null) { $telEl.Current.Name } else { "N/A" }

    $stopBtn = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, "Stop & Restore")))
    if ($stopBtn -ne $null -and $stopBtn.Current.IsEnabled) {
        $stopBtn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Seconds 1
    }
    if (-not $p.HasExited) { $p.CloseMainWindow() | Out-Null; Start-Sleep -Seconds 2; if (-not $p.HasExited) { $p.Kill() } }
    Write-Output "[$label] $tel | CPU_Sec=$cpuDelta | RAM_MB=$ramMb"
}

Invoke-ProfileRun "720p_HW" "720p" $false
Invoke-ProfileRun "720p_SW" "720p" $true
