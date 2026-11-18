$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $repoRoot

$project = Join-Path $repoRoot 'src\FolderUpscaler\FolderUpscaler.csproj'
$dist = Join-Path $repoRoot 'dist'

Write-Host 'Cleaning dist...'
if (Test-Path -LiteralPath $dist) {
    Remove-Item -LiteralPath $dist -Recurse -Force
}
New-Item -ItemType Directory -Path $dist | Out-Null

Write-Host 'Publishing win-x64 self-contained single-file exe...'
dotnet publish $project `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    --output $dist `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:PublishTrimmed=false `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -p:GenerateDocumentationFile=false
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}

Write-Host 'Removing everything except FolderUpscaler.exe from dist...'
Get-ChildItem -LiteralPath $dist -Force | Where-Object { $_.Name -ne 'FolderUpscaler.exe' } | Remove-Item -Recurse -Force

$exe = Join-Path $dist 'FolderUpscaler.exe'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
    throw "Publish did not produce $exe."
}

$sizeMb = [Math]::Round((Get-Item -LiteralPath $exe).Length / 1MB, 1)
Write-Host "Done: $exe ($sizeMb MB)"
