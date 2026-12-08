param(
    [string]$VideoPath = "C:\wallpaper\4k Red Bull 2026 RB22 Live Wallpaper _ With Download Link 4k _ F1 _ Max Verstappen _ 3840x2160 UHD_2160p.mp4",
    [int]$BenchmarkSeconds = 60,
    [int]$StabilitySeconds = 600
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$instExe = Join-Path $env:LOCALAPPDATA "Programs\MotionLockStudio\MotionLockStudio.exe"
if (-not (Test-Path $instExe)) { throw "Installed MotionLockStudio.exe not found: $instExe" }
if (-not (Test-Path $VideoPath)) { throw "Video not found: $VideoPath" }

Add-Type @"
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class GateSessionProbe {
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

$session = "$([GateSessionProbe]::GetObjName([GateSessionProbe]::GetProcessWindowStation()))\$([GateSessionProbe]::GetObjName([GateSessionProbe]::GetThreadDesktop([GateSessionProbe]::GetCurrentThreadId())))"
Write-Host "=== MotionLock Studio v1.0.1 Physical Gate ==="
Write-Host "Session: $session"
if ($session -ne "WinSta0\Default") {
    throw "BLOCKED: Must run from physical WinSta0\Default interactive desktop (current: $session)."
}

$prevWp = (Get-ItemProperty "HKCU:\Control Panel\Desktop" -Name WallPaper -ErrorAction SilentlyContinue).WallPaper
Write-Host "Initial Windows Wallpaper: $prevWp"

Write-Host "`n[1/4] Running $BenchmarkSeconds s physical WorkerW benchmark..."
& (Join-Path $PSScriptRoot "Invoke-DesktopBenchmark.ps1") -VideoPath $VideoPath -DurationSeconds $BenchmarkSeconds -Profile Auto
if ($LASTEXITCODE -ne 0) { throw "60s benchmark failed (exit $LASTEXITCODE)" }

Write-Host "`n[2/4] Running $StabilitySeconds s physical WorkerW stability test (includes pause/resume, switch, stop/restart, minimize/restore, active shutdown)..."
& (Join-Path $PSScriptRoot "Invoke-WorkerWStabilityTest.ps1") -VideoPathA $VideoPath -DurationSeconds $StabilitySeconds
if ($LASTEXITCODE -ne 0) { throw "Stability test failed (exit $LASTEXITCODE)" }

Write-Host "`n[3/4] Testing installed app launch + --stop-all + orphan/wallpaper check..."
$p = Start-Process -FilePath $instExe -PassThru
Start-Sleep -Seconds 3
Start-Process -FilePath $instExe -ArgumentList "--stop-all" -Wait | Out-Null
Start-Sleep -Seconds 2
$orphans = Get-Process -Name MotionLockStudio -ErrorAction SilentlyContinue
if ($orphans) { throw "Orphaned MotionLockStudio process remained after --stop-all!" }
$afterWp = (Get-ItemProperty "HKCU:\Control Panel\Desktop" -Name WallPaper -ErrorAction SilentlyContinue).WallPaper
Write-Host "[PASS] 0 orphaned processes. Wallpaper after --stop-all: $afterWp"

Write-Host "`n[4/4] Interactive UI & Explorer Restart Manual Check:"
Write-Host "  1. Open MotionLock Studio, apply your 4K AV1 video wallpaper."
Write-Host "  2. Test Pause / Resume, Stop Wallpaper, Restore Previous Wallpaper, Emergency Stop / Recovery."
Write-Host "  3. While wallpaper is active, restart Explorer (Stop-Process -Name explorer -Force) and confirm recovery."
Write-Host "  4. Click Exit MotionLock Studio and confirm 0 MotionLockStudio processes remain."
Write-Host "`n=== PHYSICAL AUTOMATED GATES PASSED ==="
