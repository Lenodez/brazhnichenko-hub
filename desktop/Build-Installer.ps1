<#
.SYNOPSIS
  Builds LocalAIHub.exe, LocalAIHub.Mcp.exe, packs payload.zip, and compiles universal GUI installer dist\LocalAIHub-Setup.exe.
#>
param(
    [string]$Version = "",
    [switch]$KeepLocalApp
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$parentRoot = Split-Path $root -Parent
$csprojPath = Join-Path $root 'LocalAIHub.csproj'
$nuget = Join-Path $root 'NuGet.Config'
if (-not (Test-Path $nuget)) { $nuget = Join-Path $parentRoot 'NuGet.Config' }
$appDir = if ($KeepLocalApp) { Join-Path $root 'Installer\build_out' } else { Join-Path $root 'app' }
$stageDir = Join-Path $root 'Installer\stage'
$resDir = Join-Path $root 'Installer\Resources'
$distDir = Join-Path $root 'dist'

if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$projXml = Get-Content $csprojPath -Raw
    $Version = ($projXml.Project.PropertyGroup.Version | Select-Object -First 1)
    if ([string]::IsNullOrWhiteSpace($Version)) { $Version = '5.4.3' }
}

function Resolve-BundledFile([string[]]$Candidates) {
    foreach ($c in $Candidates) {
        if (-not [string]::IsNullOrWhiteSpace($c) -and (Test-Path $c)) { return $c }
    }
    return $null
}

if ($KeepLocalApp -and (Test-Path $appDir)) { Remove-Item $appDir -Recurse -Force }
New-Item -ItemType Directory -Path $appDir -Force | Out-Null

Write-Host "Building Brazhnichenko Hub v$Version (out: $appDir)..." -ForegroundColor Yellow

Write-Host '[1/4] Publishing LocalAIHub.exe...' -ForegroundColor Cyan
dotnet publish $csprojPath -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -p:DebugType=none -p:Version=$Version -o $appDir --configfile $nuget
if ($LASTEXITCODE -ne 0) { throw "Failed to publish LocalAIHub.exe (exit $LASTEXITCODE)" }

Write-Host '[2/4] Publishing LocalAIHub.Mcp.exe...' -ForegroundColor Cyan
dotnet publish (Join-Path $root 'Mcp\LocalAIHub.Mcp.csproj') -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -p:DebugType=none -p:Version=$Version -o $appDir --configfile $nuget
if ($LASTEXITCODE -ne 0) { throw "Failed to publish LocalAIHub.Mcp.exe (exit $LASTEXITCODE)" }

Write-Host '[3/4] Packing payload.zip...' -ForegroundColor Cyan
if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
New-Item -ItemType Directory -Path $stageDir, $resDir, $distDir -Force | Out-Null

Copy-Item (Join-Path $appDir 'LocalAIHub.exe') $stageDir
Copy-Item (Join-Path $appDir 'LocalAIHub.Mcp.exe') $stageDir

$storyMedia = Resolve-BundledFile @(
    (Join-Path $root 'app\story_media.py'),
    (Join-Path $parentRoot 'story_media.py')
)
if ($storyMedia) { Copy-Item $storyMedia $stageDir }

$directorCtx = Resolve-BundledFile @(
    (Join-Path $root 'app\media-director-context.md'),
    (Join-Path $parentRoot 'media-director-context.md'),
    'D:\LocalLLM\media-director-context.md'
)
if ($directorCtx) { Copy-Item $directorCtx $stageDir }

$sviInit = Resolve-BundledFile @(
    (Join-Path $root 'app\ComfyUI-LocalAIHub-SVI\__init__.py'),
    (Join-Path $parentRoot 'ComfyUI_windows_portable\ComfyUI\custom_nodes\ComfyUI-LocalAIHub-SVI\__init__.py')
)
if ($sviInit) {
    $sviStage = Join-Path $stageDir 'ComfyUI-LocalAIHub-SVI'
    New-Item -ItemType Directory -Path $sviStage -Force | Out-Null
    Copy-Item $sviInit $sviStage
}

$payloadZip = Join-Path $resDir 'payload.zip'
if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force }
Compress-Archive -Path (Join-Path $stageDir '*') -DestinationPath $payloadZip -CompressionLevel Optimal
Remove-Item $stageDir -Recurse -Force
if ($KeepLocalApp -and (Test-Path $appDir)) { Remove-Item $appDir -Recurse -Force }

Write-Host '[4/4] Compiling BrazhnichenkoHub-Setup.exe...' -ForegroundColor Cyan
dotnet publish (Join-Path $root 'Installer\LocalAIHub.Installer.csproj') -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -p:DebugType=none -p:Version=$Version -o $distDir --configfile $nuget
if ($LASTEXITCODE -ne 0) { throw "Failed to compile BrazhnichenkoHub-Setup.exe (exit $LASTEXITCODE)" }

$oldSetup = Join-Path $distDir 'LocalAIHub-Setup.exe'
if (Test-Path $oldSetup) { Remove-Item $oldSetup -Force -ErrorAction SilentlyContinue }

$setupExe = Join-Path $distDir 'BrazhnichenkoHub-Setup.exe'
$mb = [math]::Round((Get-Item $setupExe).Length / 1MB, 2)
Write-Host "DONE! Universal installer v$Version ready: $setupExe ($mb MB)" -ForegroundColor Green
