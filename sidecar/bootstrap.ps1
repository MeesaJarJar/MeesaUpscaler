<#
.SYNOPSIS
    Creates the Python environment and downloads the model for the Kandinsky
    ImageSR 2.0 sidecar used by FolderUpscaler.

.DESCRIPTION
    Installs into the current user's local application data, so no administrator
    rights and no changes to the repository are needed:

        %LOCALAPPDATA%\FolderUpscaler\kandinsky-venv       Python environment
        %LOCALAPPDATA%\FolderUpscaler\models\kandinsky-imagesr
                                                            model bundle (~7.6 GB)
        %LOCALAPPDATA%\FolderUpscaler\models\kandinsky-imagesr-gguf
                                                            optional Q8_0 bundle (~4.2 GB, -Gguf)

    The script is idempotent. It skips work that is already valid and exits 0
    with the interpreter and model paths on success.

    Requires Python 3.10+ on PATH (the `py` launcher is preferred). Windows
    PowerShell 5.1 compatible.

.PARAMETER Force
    Rebuild the virtual environment and re-run the model snapshot download.

.PARAMETER Gguf
    Also install the `gguf` package and download the optional Q8_0 GGUF
    transformer (about 4.2 GB) used by the sidecar's `--gguf` flag. The default
    install stays BF16-only.

.EXAMPLE
    .\sidecar\bootstrap.ps1

.EXAMPLE
    .\sidecar\bootstrap.ps1 -Force

.EXAMPLE
    .\sidecar\bootstrap.ps1 -Gguf
#>
[CmdletBinding()]
param(
    [switch]$Force,
    [switch]$Gguf
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$modelId = 'kandinskylab/Kandinsky-ImageSR-2.0'
$modelRevision = 'a4c0b6cdb9456c7dca23771303d5059d8b610807'
$allowPatterns = @(
    'model_index.json',
    'transformer/*.json',
    'transformer/*.safetensors',
    'vae/*'
)

$rootDir = Join-Path $env:LOCALAPPDATA 'FolderUpscaler'
$venvDir = Join-Path $rootDir 'kandinsky-venv'
$venvPython = Join-Path $venvDir 'Scripts\python.exe'
$modelDir = Join-Path $rootDir 'models\kandinsky-imagesr'
$transformerFile = Join-Path $modelDir 'transformer\diffusion_pytorch_model.safetensors'
$requirementsFile = Join-Path $PSScriptRoot 'requirements.txt'
$minTransformerBytes = [long]7500000000

# Optional Q8_0 transformer: same diffusers config bundle, 4 GB quantized weights.
$ggufModelId = 'kandinskylab/Kandinsky-ImageSR-2.0-GGUF'
$ggufModelDir = Join-Path $rootDir 'models\kandinsky-imagesr-gguf'
$ggufFile = Join-Path $ggufModelDir 'Kandinsky-ImageSR-2.0-x1-Q8_0.gguf'
$ggufAllowPatterns = @(
    'model_index.json',
    'transformer/*.json',
    'vae/*',
    '*.gguf',
    'LICENSE',
    'README.md'
)
$minGgufBytes = [long]4000000000

function Fail {
    param([Parameter(Mandatory)][string]$Message)

    Write-Host "ERROR: $Message" -ForegroundColor Red
    exit 1
}

function Find-BasePython {
    $candidates = @(
        @{ Name = 'py'; Args = @('-3.12') },
        @{ Name = 'py'; Args = @('-3') },
        @{ Name = 'python'; Args = @() }
    )

    foreach ($candidate in $candidates) {
        $command = Get-Command $candidate.Name -ErrorAction SilentlyContinue
        if (-not $command) {
            continue
        }

        $arguments = $candidate.Args
        try {
            $version = & $command.Source @arguments -c "import sys; print('%d.%d' % sys.version_info[:2])" 2>$null
        }
        catch {
            continue
        }
        if ($LASTEXITCODE -ne 0 -or -not $version) {
            continue
        }

        $parts = "$version".Trim().Split('.')
        if ($parts.Count -ne 2) {
            continue
        }
        if ([int]$parts[0] -lt 3 -or ([int]$parts[0] -eq 3 -and [int]$parts[1] -lt 10)) {
            continue
        }

        Write-Host "Using Python $version ($($command.Source))"
        return @{ Path = $command.Source; Args = $arguments; Version = "$version" }
    }

    return $null
}

function Test-ModelPresent {
    if (-not (Test-Path -LiteralPath $transformerFile -PathType Leaf)) {
        return $false
    }
    return (Get-Item -LiteralPath $transformerFile).Length -ge $minTransformerBytes
}

function Test-GgufPresent {
    if (-not (Test-Path -LiteralPath $ggufFile -PathType Leaf)) {
        return $false
    }
    return (Get-Item -LiteralPath $ggufFile).Length -ge $minGgufBytes
}

try {
    if (-not (Test-Path -LiteralPath $requirementsFile -PathType Leaf)) {
        Fail "requirements.txt not found next to this script: $requirementsFile"
    }

    New-Item -ItemType Directory -Path $rootDir -Force | Out-Null

    $basePython = Find-BasePython
    if ($null -eq $basePython) {
        Fail 'No Python 3.10+ interpreter found. Install Python 3.10 or newer and retry.'
    }

    if ($Force -and (Test-Path -LiteralPath $venvDir)) {
        Write-Host "Removing existing environment at $venvDir"
        Remove-Item -LiteralPath $venvDir -Recurse -Force
    }

    if (-not (Test-Path -LiteralPath $venvPython -PathType Leaf)) {
        Write-Host "Creating virtual environment at $venvDir"
        $pythonArgs = $basePython.Args
        & $basePython.Path @pythonArgs -m venv $venvDir
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $venvPython -PathType Leaf)) {
            Fail "Failed to create the virtual environment at $venvDir"
        }
    }
    else {
        Write-Host "Virtual environment already exists at $venvDir"
    }

    # Windows PowerShell 5.1 may default to older TLS versions.
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    }
    catch {
        # Modern PowerShell uses the operating system defaults.
    }

    Write-Host 'Installing pip and the PyTorch CUDA 12.8 build (this is a large download)...'
    & $venvPython -m pip install --upgrade pip
    if ($LASTEXITCODE -ne 0) {
        Fail 'Failed to upgrade pip.'
    }

    & $venvPython -m pip install torch --index-url https://download.pytorch.org/whl/cu128
    if ($LASTEXITCODE -ne 0) {
        Fail 'Failed to install torch from the cu128 wheel index.'
    }

    # torch is already installed from the CUDA index; install the rest here so
    # pip cannot replace it with a PyPI build.
    $filteredRequirements = Join-Path ([System.IO.Path]::GetTempPath()) (
        'folderupscaler-requirements-{0}.txt' -f [guid]::NewGuid().ToString('N'))
    try {
        Get-Content -LiteralPath $requirementsFile |
            Where-Object { $_ -notmatch '^\s*#' -and $_ -notmatch '^\s*torch(\s|$|==|>=|<=|~=|!=)' } |
            Set-Content -LiteralPath $filteredRequirements -Encoding ASCII

        Write-Host 'Installing the remaining sidecar dependencies...'
        & $venvPython -m pip install -r $filteredRequirements
        if ($LASTEXITCODE -ne 0) {
            Fail 'Failed to install the sidecar dependencies.'
        }
    }
    finally {
        if (Test-Path -LiteralPath $filteredRequirements) {
            Remove-Item -LiteralPath $filteredRequirements -Force -ErrorAction SilentlyContinue
        }
    }

    if ($Force -or -not (Test-ModelPresent)) {
        Write-Host "Downloading $modelId at $modelRevision (about 7.6 GB)..."
        Write-Host "Destination: $modelDir"
        New-Item -ItemType Directory -Path $modelDir -Force | Out-Null

        $downloadScript = @"
from huggingface_hub import snapshot_download

snapshot_download(
    repo_id="$modelId",
    revision="$modelRevision",
    allow_patterns=$($allowPatterns | ConvertTo-Json -Compress),
    local_dir=r"$modelDir",
    token=False,
)
"@
        & $venvPython -c $downloadScript
        if ($LASTEXITCODE -ne 0) {
            Fail "Model download failed. Check your network connection and rerun: $($MyInvocation.InvocationName)"
        }
    }
    else {
        Write-Host 'Model bundle already present.'
    }

    if (-not (Test-ModelPresent)) {
        Fail "Model download finished but the transformer weights are missing or too small: $transformerFile"
    }

    $transformerSize = (Get-Item -LiteralPath $transformerFile).Length
    Write-Host ''
    Write-Host 'Kandinsky ImageSR 2.0 sidecar environment is ready.' -ForegroundColor Green
    Write-Host "  Python:  $venvPython"
    Write-Host "  Model:   $modelDir"
    Write-Host ("  Weights: {0:N0} bytes" -f $transformerSize)
    Write-Host ''
    Write-Host "Run the sidecar with:"
    Write-Host "  & '$venvPython' '$PSScriptRoot\server.py' --port 7870 --model '$modelDir'"

    if ($Gguf) {
        if ($Force -or -not (Test-GgufPresent)) {
            Write-Host ''
            Write-Host 'Installing the gguf package for the optional Q8_0 transformer...'
            & $venvPython -m pip install gguf
            if ($LASTEXITCODE -ne 0) {
                Fail 'Failed to install the gguf package.'
            }

            Write-Host "Downloading $ggufModelId (about 4.2 GB)..."
            Write-Host "Destination: $ggufModelDir"
            New-Item -ItemType Directory -Path $ggufModelDir -Force | Out-Null

            $ggufDownloadScript = @"
from huggingface_hub import snapshot_download

snapshot_download(
    repo_id="$ggufModelId",
    allow_patterns=$($ggufAllowPatterns | ConvertTo-Json -Compress),
    local_dir=r"$ggufModelDir",
    token=False,
)
"@
            & $venvPython -c $ggufDownloadScript
            if ($LASTEXITCODE -ne 0) {
                Fail "GGUF download failed. Check your network connection and rerun: $($MyInvocation.InvocationName) -Gguf"
            }
        }
        else {
            Write-Host 'GGUF transformer already present.'
        }

        if (-not (Test-GgufPresent)) {
            Fail "GGUF download finished but the transformer file is missing or too small: $ggufFile"
        }

        $ggufSize = (Get-Item -LiteralPath $ggufFile).Length
        Write-Host ''
        Write-Host 'Optional GGUF Q8_0 transformer is ready.' -ForegroundColor Green
        Write-Host "  Bundle:  $ggufModelDir"
        Write-Host ("  Weights: {0:N0} bytes" -f $ggufSize)
        Write-Host ''
        Write-Host 'Run the sidecar with the lower-VRAM variant:'
        Write-Host "  & '$venvPython' '$PSScriptRoot\server.py' --port 7870 --model '$ggufModelDir' --gguf '$ggufFile'"
        Write-Host "Set `$env:FOLDERUPSCALER_KANDINSKY_GGUF = '$ggufFile' to make the app use it."
    }

    exit 0
}
catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
