param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$issPath = Join-Path $repoRoot "installer\MotionLockStudio.iss"
$publishDir = Join-Path $repoRoot "artifacts\publish"

if (-not (Test-Path (Join-Path $publishDir "MotionLockStudio.exe"))) {
    throw "Publish directory is missing MotionLockStudio.exe. Run dotnet publish first."
}

$iscc = @(
    "${env:ProgramFiles}\Inno Setup 7\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles}\Inno Setup 6\ISCC.exe",
    "${env:LOCALAPPDATA}\Programs\Inno Setup 7\ISCC.exe",
    "${env:LOCALAPPDATA}\Programs\Inno Setup 6\ISCC.exe",
    (Get-Command ISCC.exe -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -ErrorAction SilentlyContinue)
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1

if ($iscc) {
    Write-Host "Building Inno Setup installer with $iscc..."
    & $iscc $issPath
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host "Installer created under artifacts\installer\"
} else {
    Write-Warning "Inno Setup 6 (ISCC.exe) is not installed on this machine."
    Write-Host "Creating portable ZIP archive fallback under artifacts\installer\..."
    $installerDir = Join-Path $repoRoot "artifacts\installer"
    New-Item -ItemType Directory -Force -Path $installerDir | Out-Null
    $zipPath = Join-Path $installerDir "MotionLockStudio-1.0.0-win-x64-portable.zip"
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    Compress-Archive -Path (Join-Path $publishDir "*") -DestinationPath $zipPath -CompressionLevel Optimal
    Write-Host "Created portable package: $zipPath"
    Write-Host "To build the setup EXE on a machine with Inno Setup 6, run: ISCC.exe installer\MotionLockStudio.iss"
}
