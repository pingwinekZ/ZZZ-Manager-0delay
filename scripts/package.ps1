#Requires -Version 5.1
<#
.SYNOPSIS
    Builds the framework-dependent Windows x64 release package for ZZZ Manager.

.DESCRIPTION
    Verifies the pinned OCR model, runs the unit tests, publishes a framework-dependent win-x64
    build (the user needs the .NET 10 Desktop Runtime x64), prunes debug files, checks the
    required payload, copies the docs and creates a versioned zip plus SHA-256 file under dist\.

.PARAMETER Configuration
    Build configuration. Default Release.

.PARAMETER Runtime
    .NET runtime identifier. Default win-x64.

.PARAMETER SkipTests
    Skip the unit test run (faster local packaging; CI and releases should run the tests).

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\package.ps1
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64',
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $repoRoot

$projectPath = Join-Path $repoRoot 'ZZZManager.csproj'
[xml]$projectXml = Get-Content -LiteralPath $projectPath -Raw
$versionNode = $projectXml.SelectSingleNode('/Project/PropertyGroup/Version')
$version = if ($null -ne $versionNode -and -not [string]::IsNullOrWhiteSpace($versionNode.InnerText)) {
    $versionNode.InnerText.Trim()
} else {
    '0.0.0'
}

$packageName = "ZZZManager-$version-$Runtime"
$publishRoot = Join-Path $repoRoot 'publish'
$packageDir = Join-Path $publishRoot $packageName
$distDir = Join-Path $repoRoot 'dist'
$zipPath = Join-Path $distDir "$packageName.zip"
$hashPath = "$zipPath.sha256"

function Invoke-Checked([string]$Label, [string]$FilePath, [string[]]$Arguments) {
    Write-Host "== $Label"
    & $FilePath @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Label failed with exit code $LASTEXITCODE."
    }
}

Write-Host "Packaging $packageName (version $version, runtime $Runtime)"

# 1. OCR model: download if missing, verify the pinned SHA-256.
Write-Host '== Verify OCR model'
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'fetch-ocr-model.ps1')
if ($LASTEXITCODE -ne 0) {
    throw "OCR model fetch failed with exit code $LASTEXITCODE."
}

# 2. Unit tests.
if (-not $SkipTests) {
    Invoke-Checked 'Run unit tests' 'dotnet' @(
        'run',
        '--project', (Join-Path $repoRoot 'tests\ZZZManager.Tests\ZZZManager.Tests.csproj'),
        '-c', $Configuration,
        '-p:NuGetAudit=false'
    )
}

# 3. Publish framework-dependent win-x64 (needs the .NET 10 Desktop Runtime x64).
if (Test-Path -LiteralPath $packageDir) {
    Remove-Item -LiteralPath $packageDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $packageDir | Out-Null

Invoke-Checked 'Publish framework-dependent build' 'dotnet' @(
    'publish', $projectPath,
    '-c', $Configuration,
    '-r', $Runtime,
    '--self-contained', 'false',
    '-p:NuGetAudit=false',
    '-p:DebugType=None',
    '-p:DebugSymbols=false',
    '-p:PublishReadyToRun=false',
    '-o', $packageDir
)

# 4. Keep the payload small and free of debug/runtime diagnostics.
$pruneNames = @(
    'createdump.exe',
    'mscordbi.dll',
    'mscordaccore.dll',
    'onnxruntime.lib',
    'onnxruntime_providers_shared.lib'
)
foreach ($name in $pruneNames) {
    Get-ChildItem -LiteralPath $packageDir -Filter $name -File -ErrorAction SilentlyContinue |
        Remove-Item -Force
}
Get-ChildItem -LiteralPath $packageDir -Filter 'mscordaccore_*.dll' -File -ErrorAction SilentlyContinue |
    Remove-Item -Force
Get-ChildItem -LiteralPath $packageDir -Filter '*.pdb' -File -Recurse -ErrorAction SilentlyContinue |
    Remove-Item -Force

# 5. Verify the required runtime payload is present.
$required = @(
    'ZZZManager.exe',
    'ZZZManager.dll',
    'Microsoft.ML.OnnxRuntime.dll',
    'onnxruntime.dll',
    'Data\scan_profiles.json',
    'Data\catalogs\agent_full_names.json',
    'Data\catalogs\character_names_en.json',
    'Data\catalogs\disc_names_en.json',
    'Data\catalogs\stat_labels_en.json',
    'Resources\models\PP-OCRv5_mobile_rec_infer.onnx',
    'Resources\models\characterDict.txt'
)
foreach ($relative in $required) {
    $path = Join-Path $packageDir $relative
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Published package is missing required file: $relative"
    }
}

# 6. Copy user-facing docs into the package.
$docs = @('README.md', 'MANAGER_API.md', 'LICENSE', 'THIRD_PARTY_NOTICES.md')
foreach ($doc in $docs) {
    $source = Join-Path $repoRoot $doc
    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) {
        throw "Documentation file is missing: $doc"
    }
    Copy-Item -LiteralPath $source -Destination (Join-Path $packageDir $doc) -Force
}

# 7. Smoke-check the packaged executable (profiles + OCR model preflight, no game needed).
# Start-Process -Wait makes sure the GUI-subsystem executable has exited before zipping files.
Write-Host '== Packaged preflight smoke check'
$exePath = Join-Path $packageDir 'ZZZManager.exe'
$tempRoot = [IO.Path]::GetTempPath()
$preflightOut = Join-Path $tempRoot "zzzmanager-preflight-$PID.out"
$preflightErr = Join-Path $tempRoot "zzzmanager-preflight-$PID.err"
Remove-Item -LiteralPath $preflightOut, $preflightErr -Force -ErrorAction SilentlyContinue
try {
    $process = Start-Process -FilePath $exePath -ArgumentList '--preflight' -Wait -PassThru `
        -RedirectStandardOutput $preflightOut -RedirectStandardError $preflightErr
    if ($process.ExitCode -ne 0) {
        $details = @()
        if (Test-Path -LiteralPath $preflightOut) { $details += Get-Content -LiteralPath $preflightOut -Raw }
        if (Test-Path -LiteralPath $preflightErr) { $details += Get-Content -LiteralPath $preflightErr -Raw }
        throw "Packaged preflight failed with exit code $($process.ExitCode).`n$($details -join "`n")"
    }
} finally {
    Remove-Item -LiteralPath $preflightOut, $preflightErr -Force -ErrorAction SilentlyContinue
}

# 8. Zip the package folder and write its SHA-256 checksum.
New-Item -ItemType Directory -Force -Path $distDir | Out-Null
if (Test-Path -LiteralPath $zipPath) {
    Remove-Item -LiteralPath $zipPath -Force
}
if (Test-Path -LiteralPath $hashPath) {
    Remove-Item -LiteralPath $hashPath -Force
}
Compress-Archive -LiteralPath $packageDir -DestinationPath $zipPath -CompressionLevel Optimal

$hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath $hashPath -Value "$hash  $packageName.zip" -Encoding ASCII

$zipSizeMb = [Math]::Round((Get-Item -LiteralPath $zipPath).Length / 1MB, 1)
Write-Host ''
Write-Host "Package:  $zipPath ($zipSizeMb MB)"
Write-Host "SHA-256:  $hash"
Write-Host "Checksum: $hashPath"
Write-Host "Folder:   $packageDir"
