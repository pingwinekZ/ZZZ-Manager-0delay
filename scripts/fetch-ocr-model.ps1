#Requires -Version 5.1
<#
.SYNOPSIS
    Downloads the pinned PP-OCRv5 mobile recognition model used by ZZZ Manager.

.DESCRIPTION
    The ONNX model is not tracked in Git. This script downloads the official release asset,
    verifies its SHA-256 and places it in Resources\models so the build copies it next to the app.

.PARAMETER OutputPath
    Where to write the model. Defaults to Resources\models\PP-OCRv5_mobile_rec_infer.onnx
    relative to the repository root.

.PARAMETER Force
    Re-download even when a file with the correct hash already exists.
#>
[CmdletBinding()]
param(
    [string]$OutputPath,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

$modelUrl = 'https://github.com/ZztIsolation/ZZZ-Scanner.Next/releases/download/ocr-model-ppocrv5/PP-OCRv5_mobile_rec_infer.onnx'
$expectedSha256 = '70ca955eba4729651da42e7cbcc69aaf41a601939ee5ffaa7a90efdfcd13db6d'

$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $OutputPath = Join-Path $repoRoot 'Resources\models\PP-OCRv5_mobile_rec_infer.onnx'
}

$OutputPath = [IO.Path]::GetFullPath($OutputPath)
$outputDirectory = Split-Path -Parent $OutputPath
if (-not (Test-Path -LiteralPath $outputDirectory)) {
    New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null
}

function Get-Sha256([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

if (-not $Force -and (Test-Path -LiteralPath $OutputPath)) {
    $existing = Get-Sha256 $OutputPath
    if ($existing -eq $expectedSha256) {
        Write-Host "OCR model already present and verified: $OutputPath"
        exit 0
    }
    Write-Host "Existing file has an unexpected hash ($existing); downloading again."
}

$tempPath = "$OutputPath.download"
if (Test-Path -LiteralPath $tempPath) {
    Remove-Item -LiteralPath $tempPath -Force
}

Write-Host "Downloading PP-OCRv5 mobile recognizer from $modelUrl"
$ProgressPreference = 'SilentlyContinue'
Invoke-WebRequest -Uri $modelUrl -OutFile $tempPath -UseBasicParsing

$actual = Get-Sha256 $tempPath
if ($actual -ne $expectedSha256) {
    Remove-Item -LiteralPath $tempPath -Force -ErrorAction SilentlyContinue
    throw "OCR model SHA-256 mismatch. Expected $expectedSha256, got $actual."
}

Move-Item -LiteralPath $tempPath -Destination $OutputPath -Force
Write-Host "Saved $OutputPath (sha256 $actual)"
