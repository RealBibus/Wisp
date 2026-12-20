<#
.SYNOPSIS
Publishes Wisp, builds OTA ZIP bundles and the custom Windows installer.

.DESCRIPTION
1. Publishes the Avalonia client (self-contained by default).
2. Adds GoPing compatibility files to the win-x64 payload.
3. Creates Wisp-win-x64.zip and GoPing-win-x64.zip with SHA-256 files.
4. Builds Wisp-Setup-v{version}-win-x64.exe with the ZIP embedded; no Inno Setup.

Usage:
  powershell -ExecutionPolicy Bypass -File .\installer\build-installer.ps1
  powershell -ExecutionPolicy Bypass -File .\installer\build-installer.ps1 -SkipInstaller
#>

[CmdletBinding()]
param(
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',

    [string]$Runtime = 'win-x64',

    [bool]$SelfContained = $true,

    [switch]$SkipInstaller
)

$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = Resolve-Path (Join-Path $scriptDir '..')
$project = Join-Path $repoRoot 'Wisp.Messenger\Wisp.Messenger.csproj'
$publishDir = Join-Path $scriptDir "publish\$Runtime"
$outputDir = Join-Path $scriptDir 'output'

if (-not (Test-Path $project)) { throw "Project not found: $project" }

[xml]$csprojXml = Get-Content $project
$version = $csprojXml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { $version = '1.2.1-beta.1' }

Write-Host "==> Publishing Wisp $version" -ForegroundColor Cyan
Write-Host "    Config: $Configuration | Runtime: $Runtime | Self-contained: $SelfContained"

if (Test-Path $publishDir) { Remove-Item -Recurse -Force $publishDir }
New-Item -ItemType Directory -Force -Path $publishDir | Out-Null
New-Item -ItemType Directory -Force -Path $outputDir | Out-Null

$sc = if ($SelfContained) { 'true' } else { 'false' }
dotnet publish $project `
    -c $Configuration `
    -r $Runtime `
    --self-contained $sc `
    -o $publishDir `
    /p:PublishSingleFile=false `
    /p:IncludeNativeLibrariesForSelfExtract=false

if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }
if ($SkipInstaller) { Write-Host "==> Publish only (-SkipInstaller)." -ForegroundColor Yellow; exit 0 }
if ($Runtime -ne 'win-x64') { Write-Host "==> Custom installer is only built for win-x64."; exit 0 }

# The old GoPing updater looks for GoPing.exe and restarts that file.
# These compatibility copies let it apply the Wisp payload and hand off to Wisp.exe.
foreach ($name in @('Wisp.exe', 'Wisp.dll', 'Wisp.deps.json', 'Wisp.runtimeconfig.json')) {
    $source = Join-Path $publishDir $name
    if (-not (Test-Path $source)) { throw "Publish output is missing $name" }
    $targetName = $name -replace '^Wisp', 'GoPing'
    Copy-Item -Force $source (Join-Path $publishDir $targetName)
}

$zipPath = Join-Path $outputDir "Wisp-$Runtime.zip"
$goPingZipPath = Join-Path $outputDir 'GoPing-win-x64.zip'
foreach ($path in @($zipPath, $goPingZipPath, "$zipPath.sha256", "$goPingZipPath.sha256")) {
    if (Test-Path $path) { Remove-Item -Force $path }
}

Write-Host "==> Packing OTA payload..." -ForegroundColor Cyan
Compress-Archive -Path (Join-Path $publishDir '*') -DestinationPath $zipPath -CompressionLevel Optimal
Copy-Item -Force $zipPath $goPingZipPath

foreach ($path in @($zipPath, $goPingZipPath)) {
    $name = Split-Path -Leaf $path
    $hash = (Get-FileHash $path -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -Path "$path.sha256" -Value "$hash  $name" -Encoding ascii
    $sizeMb = [math]::Round((Get-Item $path).Length / 1MB, 1)
    Write-Host "    $path ($sizeMb MB)" -ForegroundColor Green
    Write-Host "    sha256: $hash" -ForegroundColor Green
}

& (Join-Path $scriptDir 'build-custom-installer.ps1') `
    -Version $version `
    -Runtime $Runtime `
    -ZipPath $zipPath `
    -OutputDir $outputDir

Write-Host "==> Release artifacts are ready in $outputDir" -ForegroundColor Green
