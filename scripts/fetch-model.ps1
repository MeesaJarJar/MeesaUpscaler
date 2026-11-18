<#
.SYNOPSIS
    Downloads and verifies the Real-ESRGAN x4plus ONNX model used by FolderUpscaler.

.DESCRIPTION
    The model is intentionally not committed to the repository (it is about 64 MiB).
    This script downloads it from Hugging Face, verifies the exact size and SHA-256,
    and places it at:

        src\FolderUpscaler.Core\Assets\RealESRGAN_x4plus.onnx

    The Core project embeds that file as a resource during the build. The script is
    idempotent: if a valid model is already in place it prints success and exits
    without downloading.

    Model: Real-ESRGAN x4plus weights (RealESRGAN_x4plus), BSD-3-Clause.
    Upstream project: https://github.com/xinntao/Real-ESRGAN
    ONNX source: https://huggingface.co/SceneWorks/real-esrgan-onnx

    The model is fetched only for source builds. The release executable embeds it,
    so end users do not download anything at runtime.

.PARAMETER Force
    Download and verify the model again even if a valid copy already exists.

.EXAMPLE
    .\scripts\fetch-model.ps1

.EXAMPLE
    .\scripts\fetch-model.ps1 -Force
#>
[CmdletBinding()]
param(
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$expectedSize = 67051616L
$expectedSha256 = '5c586662929cbc686c1a5c38d9c060dbdb4ea5863a1f7672b8c0761e6b89c033'
$modelUrl = 'https://huggingface.co/SceneWorks/real-esrgan-onnx/resolve/main/real_esrgan_x4.onnx'

$repoRoot = Split-Path -Parent $PSScriptRoot
$assetsDir = Join-Path $repoRoot 'src\FolderUpscaler.Core\Assets'
$destination = Join-Path $assetsDir 'RealESRGAN_x4plus.onnx'
$tempFile = Join-Path ([System.IO.Path]::GetTempPath()) (
    'RealESRGAN_x4plus_{0}.onnx' -f [guid]::NewGuid().ToString('N'))

function Get-LowercaseSha256 {
    param([Parameter(Mandatory)][string]$Path)

    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Test-ModelFile {
    param([Parameter(Mandatory)][string]$Path)

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        return $false
    }

    $file = Get-Item -LiteralPath $Path
    if ($file.Length -ne $expectedSize) {
        return $false
    }

    return (Get-LowercaseSha256 -Path $Path) -eq $expectedSha256
}

if (-not $Force -and (Test-ModelFile -Path $destination)) {
    Write-Host 'Real-ESRGAN model is already present and verified.'
    Write-Host "  Path:   $destination"
    Write-Host "  Size:   $expectedSize bytes"
    Write-Host "  SHA256: $expectedSha256"
    exit 0
}

Write-Host 'Real-ESRGAN x4plus model'
Write-Host "  Source:  $modelUrl"
Write-Host "  Dest:    $destination"
Write-Host '  License: BSD-3-Clause (Real-ESRGAN weights, embedded for builds)'
Write-Host 'Downloading (about 64 MiB)...'

try {
    # Windows PowerShell 5.1 defaults to older TLS versions on some systems.
    # PowerShell 7 / .NET uses the OS defaults and may ignore this setting.
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
}
catch {
    # Keep going; modern PowerShell uses the operating system's TLS defaults.
}

try {
    Invoke-WebRequest -Uri $modelUrl -OutFile $tempFile -UseBasicParsing
}
catch {
    if (Test-Path -LiteralPath $tempFile) {
        Remove-Item -LiteralPath $tempFile -Force -ErrorAction SilentlyContinue
    }

    Write-Host "ERROR: Could not download the Real-ESRGAN model from $modelUrl" -ForegroundColor Red
    Write-Host "       $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}

try {
    $actualSize = (Get-Item -LiteralPath $tempFile).Length
    if ($actualSize -ne $expectedSize) {
        throw "Size mismatch: expected $expectedSize bytes, got $actualSize bytes."
    }

    $actualSha256 = Get-LowercaseSha256 -Path $tempFile
    if ($actualSha256 -ne $expectedSha256) {
        throw "SHA-256 mismatch: expected $expectedSha256, got $actualSha256."
    }

    New-Item -ItemType Directory -Path $assetsDir -Force | Out-Null
    Move-Item -LiteralPath $tempFile -Destination $destination -Force
}
catch {
    if (Test-Path -LiteralPath $tempFile) {
        Remove-Item -LiteralPath $tempFile -Force -ErrorAction SilentlyContinue
    }

    Write-Host "ERROR: The downloaded Real-ESRGAN model failed verification; nothing was installed." -ForegroundColor Red
    Write-Host "       $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}

Write-Host 'Real-ESRGAN model downloaded and verified.'
Write-Host "  Path:   $destination"
Write-Host "  Size:   $expectedSize bytes"
Write-Host "  SHA256: $expectedSha256"
