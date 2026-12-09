param(
    [string]$Configuration = "Release",
    [string]$Version = "1.0.2",
    [string]$ProductVersion = "1.0.2.0",
    [string]$FileVersion = "1.0.2.0",
    [string]$PublishDir = "",
    [string]$OutputDir = "",
    [switch]$SkipInstaller
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$issPath = Join-Path $repoRoot "installer\MotionLockStudio.iss"

if ([string]::IsNullOrWhiteSpace($PublishDir)) {
    $PublishDir = Join-Path $repoRoot "artifacts\publish"
} elseif (-not [System.IO.Path]::IsPathRooted($PublishDir)) {
    $PublishDir = Join-Path $repoRoot $PublishDir
}

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repoRoot "artifacts\installer"
} elseif (-not [System.IO.Path]::IsPathRooted($OutputDir)) {
    $OutputDir = Join-Path $repoRoot $OutputDir
}

if (-not (Test-Path (Join-Path $PublishDir "MotionLockStudio.exe"))) {
    throw "Publish directory is missing MotionLockStudio.exe: $PublishDir"
}

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

# 1. Clean portable staging directory with strict x64-only & zero-PDB exclusions matching MotionLockStudio.iss
$stageDir = Join-Path $OutputDir "portable_stage"
if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stageDir | Out-Null

$allPublishFiles = Get-ChildItem -Path $PublishDir -Recurse -File
foreach ($f in $allPublishFiles) {
    $rel = $f.FullName.Substring($PublishDir.TrimEnd('\','/').Length + 1)
    if ($rel -match '^(?i)libvlc[\\/](win-x86|win-arm64)[\\/]') { continue }
    if ($f.Extension -ieq '.pdb') { continue }
    if ($f.Extension -match '^(?i)\.(tmp|log|trx)$') { continue }
    if ($rel -match '^(?i)(logs|qa_reports|publish)[\\/]') { continue }

    $dest = Join-Path $stageDir $rel
    $destParent = Split-Path -Parent $dest
    if (-not (Test-Path $destParent)) { New-Item -ItemType Directory -Force -Path $destParent | Out-Null }
    Copy-Item -Path $f.FullName -Destination $dest -Force
}

# Sync MotionLockStudio.scr if needed and copy required license/notice/portable docs
$exeStage = Join-Path $stageDir "MotionLockStudio.exe"
$scrStage = Join-Path $stageDir "MotionLockStudio.scr"
if (-not (Test-Path $scrStage)) {
    Copy-Item -Path $exeStage -Destination $scrStage -Force
}
foreach ($doc in @("LICENSE", "THIRD_PARTY_NOTICES.md", "README.md", "INSTALL.md")) {
    $docSrc = Join-Path $repoRoot $doc
    if (-not (Test-Path $docSrc)) { throw "Required documentation/license file missing: $docSrc" }
    Copy-Item -Path $docSrc -Destination (Join-Path $stageDir $doc) -Force
}

# 2. Strict pre-ZIP validation gate (fail immediately on any violation)
$forbiddenArch = @(Get-ChildItem -Path $stageDir -Recurse -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '^(?i)(win-x86|win-arm64)$' })
if ($forbiddenArch.Count -gt 0) {
    throw "Packaging gate failed: forbidden non-x64 directories present in staging: $($forbiddenArch.FullName -join ', ')"
}
$forbiddenPdb = @(Get-ChildItem -Path $stageDir -Recurse -File -Filter "*.pdb" -ErrorAction SilentlyContinue)
if ($forbiddenPdb.Count -gt 0) {
    throw "Packaging gate failed: PDB files present in staging: $($forbiddenPdb.FullName -join ', ')"
}
$requiredFiles = @(
    "MotionLockStudio.exe",
    "MotionLockStudio.scr",
    "MotionLockStudio.dll",
    "MotionLockDecoder.dll",
    "LibVLCSharp.dll",
    "LibVLCSharp.WPF.dll",
    "LICENSE",
    "THIRD_PARTY_NOTICES.md",
    "README.md",
    "INSTALL.md",
    "libvlc\win-x64\libvlc.dll",
    "libvlc\win-x64\libvlccore.dll"
)
foreach ($req in $requiredFiles) {
    if (-not (Test-Path (Join-Path $stageDir $req))) {
        throw "Packaging gate failed: required x64/notice file missing from portable staging: $req"
    }
}
$exeHash = (Get-FileHash $exeStage -Algorithm SHA256).Hash.ToLowerInvariant()
$scrHash = (Get-FileHash $scrStage -Algorithm SHA256).Hash.ToLowerInvariant()
if ($exeHash -ne $scrHash) {
    throw "Packaging gate failed: MotionLockStudio.exe ($exeHash) and MotionLockStudio.scr ($scrHash) are not byte-identical."
}

$zipName = "MotionLockStudio-$Version-win-x64-portable.zip"
$zipPath = Join-Path $OutputDir $zipName
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Compress-Archive -Path (Join-Path $stageDir "*") -DestinationPath $zipPath -CompressionLevel Optimal

# Verify final ZIP entries independently
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zipReader = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
$zipEntries = @($zipReader.Entries)
$zipForbidden = @($zipEntries | Where-Object { $_.FullName -match '(?i)(win-x86|win-arm64|\.pdb$|\.tmp$|\.log$)' })
$zipReader.Dispose()
if ($zipForbidden.Count -gt 0) {
    throw "Packaging gate failed: forbidden entries inside $zipName : $($zipForbidden.FullName -join ', ')"
}

$exePathOut = $null
if (-not $SkipInstaller) {
    $iscc = @(
        "${env:ProgramFiles}\Inno Setup 7\ISCC.exe",
        "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe",
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "${env:ProgramFiles}\Inno Setup 6\ISCC.exe",
        "${env:LOCALAPPDATA}\Programs\Inno Setup 7\ISCC.exe",
        "${env:LOCALAPPDATA}\Programs\Inno Setup 6\ISCC.exe",
        (Get-Command ISCC.exe -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -ErrorAction SilentlyContinue)
    ) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1

    if (-not $iscc) {
        throw "Inno Setup compiler (ISCC.exe) not found."
    }

    Write-Host "Building Inno Setup installer with $iscc..."
    & $iscc "/DMyAppVersion=$Version" "/DMyProductVersion=$ProductVersion" "/DMyFileVersion=$FileVersion" "/DPublishDir=$PublishDir" "/DOutputDir=$OutputDir" $issPath
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $exePathOut = Join-Path $OutputDir "MotionLockStudio-Setup-$Version-win-x64.exe"
}

$hashTargets = @($zipPath)
if ($exePathOut -and (Test-Path $exePathOut)) { $hashTargets = @($exePathOut, $zipPath) }
$shaFile = Join-Path $OutputDir "SHA256SUMS.txt"
Get-FileHash $hashTargets -Algorithm SHA256 | ForEach-Object {
    "$($_.Hash.ToLowerInvariant())  $(Split-Path $_.Path -Leaf)"
} | Set-Content -Path $shaFile -Encoding UTF8

$auditReport = [ordered]@{
    TimestampUtc          = (Get-Date).ToUniversalTime().ToString("o")
    Version               = $Version
    PublishDir            = $PublishDir
    OutputDir             = $OutputDir
    PortableZip           = $zipName
    PortableZipBytes      = (Get-Item $zipPath).Length
    PortableZipEntryCount = $zipEntries.Count
    PortableForbiddenCount = $zipForbidden.Count
    ExeHashSha256         = $exeHash
    ScrHashSha256         = $scrHash
    ExeScrByteIdentical   = ($exeHash -eq $scrHash)
    NoticesIncluded       = @("LICENSE", "THIRD_PARTY_NOTICES.md", "README.md", "INSTALL.md")
    SetupExe              = if ($exePathOut -and (Test-Path $exePathOut)) { Split-Path $exePathOut -Leaf } else { "Skipped" }
    SetupExeBytes         = if ($exePathOut -and (Test-Path $exePathOut)) { (Get-Item $exePathOut).Length } else { 0 }
    Status                = "PASS"
}
$auditReport | ConvertTo-Json -Depth 4 | Set-Content -Path (Join-Path $OutputDir "PACKAGING_AUDIT.json") -Encoding UTF8

Write-Host "=== Packaging Complete ($OutputDir) ==="
Get-Content $shaFile
