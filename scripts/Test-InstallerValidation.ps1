param(
    [string]$Version = "1.0.2",
    [string]$InstallerExe = "",
    [string]$PortableZip = "",
    [string]$ShaManifest = "",
    [switch]$ExecuteInDisposableEnv
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($InstallerExe)) {
    $InstallerExe = Join-Path $repoRoot "artifacts\installer\MotionLockStudio-Setup-$Version-win-x64.exe"
}
if ([string]::IsNullOrWhiteSpace($ShaManifest)) {
    $ShaManifest = Join-Path (Split-Path -Parent $InstallerExe) "SHA256SUMS.txt"
}
$issPath = Join-Path $repoRoot "installer\MotionLockStudio.iss"

Write-Host "=== MotionLock Studio $Version Installer Validation ==="
if (-not (Test-Path $InstallerExe)) { throw "Installer not found: $InstallerExe" }

$actualHash = (Get-FileHash $InstallerExe -Algorithm SHA256).Hash.ToLowerInvariant()
if (Test-Path $ShaManifest) {
    $manifestLines = Get-Content $ShaManifest
    $installerName = [System.IO.Path]::GetFileName($InstallerExe)
    $matched = $manifestLines | Where-Object { $_ -match "^$actualHash\s+$([regex]::Escape($installerName))$" }
    if (-not $matched) {
        throw "SHA-256 mismatch for $installerName! Actual=$actualHash"
    }
    Write-Host "[PASS] SHA-256 verified: $actualHash"
}

$expectedFileVersion = if ($Version -match '^\d+\.\d+\.\d+$') { "$Version.0" } else { $Version }
$vi = (Get-Item $InstallerExe).VersionInfo
if ($vi.ProductVersion.Trim() -ne $expectedFileVersion -and $vi.ProductVersion.Trim() -ne $Version) {
    throw "Unexpected ProductVersion: $($vi.ProductVersion) (expected $Version or $expectedFileVersion)"
}
if ($vi.FileVersion.Trim() -ne $expectedFileVersion) {
    throw "Unexpected FileVersion: $($vi.FileVersion) (expected $expectedFileVersion)"
}
Write-Host "[PASS] VersionInfo verified: File=$($vi.FileVersion.Trim()) Product=$($vi.ProductVersion.Trim())"

$issText = Get-Content $issPath -Raw
if ($issText -notmatch 'PrivilegesRequired=lowest' -or $issText -notmatch 'AppMutex=Local\\MotionLockStudio_SingleInstance_Mutex') {
    throw "Installer script missing lowest-privilege or AppMutex configuration."
}
Write-Host "[PASS] PrivilegesRequired=lowest and AppMutex verified in MotionLockStudio.iss"

if (-not $ExecuteInDisposableEnv) {
    Write-Host "[INFO] Non-destructive static validation complete. Pass -ExecuteInDisposableEnv inside a disposable Windows Sandbox or test account to run live install/upgrade/uninstall."
    exit 0
}

Write-Host "Running live per-user silent install in disposable environment..."
$userDataDir = Join-Path $env:LOCALAPPDATA "MotionLockStudio"
New-Item -ItemType Directory -Force -Path $userDataDir | Out-Null
$sentinel = Join-Path $userDataDir "qa_preserve_sentinel.txt"
"preserve-me" | Set-Content $sentinel -Encoding UTF8

$pInstall = Start-Process -FilePath $installerExe -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /TASKS="desktopicon"' -Wait -PassThru
if ($pInstall.ExitCode -ne 0) { throw "Install failed with exit code $($pInstall.ExitCode)" }

$installedExe = Join-Path $env:LOCALAPPDATA "Programs\MotionLockStudio\MotionLockStudio.exe"
$startMenuLnk = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\MotionLock Studio\MotionLock Studio.lnk"
$desktopLnk = Join-Path ([Environment]::GetFolderPath("Desktop")) "MotionLock Studio.lnk"
if (-not (Test-Path $installedExe)) { throw "Installed EXE missing: $installedExe" }
if (-not (Test-Path $startMenuLnk)) { throw "Start Menu shortcut missing: $startMenuLnk" }
if (-not (Test-Path $desktopLnk)) { throw "Desktop shortcut missing: $desktopLnk" }
Write-Host "[PASS] Fresh install & shortcuts verified."

# Upgrade in-place
$pUpgrade = Start-Process -FilePath $installerExe -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -Wait -PassThru
if ($pUpgrade.ExitCode -ne 0) { throw "Upgrade failed with exit code $($pUpgrade.ExitCode)" }
Write-Host "[PASS] In-place upgrade verified."

# Uninstall and verify user data preservation
$uninst = Get-ChildItem (Join-Path $env:LOCALAPPDATA "Programs\MotionLockStudio") -Filter "unins*.exe" | Select-Object -First 1
$pUninst = Start-Process -FilePath $uninst.FullName -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -Wait -PassThru
if ($pUninst.ExitCode -ne 0) { throw "Uninstall failed with exit code $($pUninst.ExitCode)" }
if (-not (Test-Path $sentinel)) { throw "User data sentinel was deleted during uninstall!" }
Remove-Item $sentinel -Force -ErrorAction SilentlyContinue
if (Get-Process -Name MotionLockStudio -ErrorAction SilentlyContinue) { throw "Orphaned MotionLockStudio process found after uninstall!" }
Write-Host "[PASS] Uninstall & user data preservation verified with zero orphaned processes."
