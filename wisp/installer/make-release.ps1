<#
.SYNOPSIS
Prepares the Wisp beta release files for GitHub Releases.

.DESCRIPTION
Win-x64 produces both OTA ZIP bundles, their SHA-256 files and the custom
installer with the ZIP embedded. Other runtimes produce only their ZIP bundle.

After the build, create a GitHub prerelease with tag v{version}, attach all
files from installer\output and enable the Beta updates channel in clients.
#>

[CmdletBinding()]
param(
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',

    [string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$project = Join-Path $scriptDir '..\Wisp.Messenger\Wisp.Messenger.csproj'
[xml]$csproj = Get-Content $project
$version = $csproj.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { $version = '1.2.1-beta.1' }

if ($Runtime -eq 'win-x64') {
    & (Join-Path $scriptDir 'build-installer.ps1') -Configuration $Configuration -Runtime $Runtime
} else {
    & (Join-Path $scriptDir 'build-installer.ps1') -Configuration $Configuration -Runtime $Runtime -SkipInstaller
    if ($LASTEXITCODE -ne 0) { throw 'publish failed' }

    $outputDir = Join-Path $scriptDir 'output'
    $publishDir = Join-Path $scriptDir "publish\$Runtime"
    New-Item -ItemType Directory -Force -Path $outputDir | Out-Null
    $zipPath = Join-Path $outputDir "Wisp-$Runtime.zip"
    if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
    Compress-Archive -Path (Join-Path $publishDir '*') -DestinationPath $zipPath -CompressionLevel Optimal
    $name = Split-Path -Leaf $zipPath
    $hash = (Get-FileHash $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -Path "$zipPath.sha256" -Value "$hash  $name" -Encoding ascii
    Write-Host "==> $zipPath" -ForegroundColor Green
    Write-Host "    sha256: $hash" -ForegroundColor Green
}

if ($LASTEXITCODE -ne 0) { throw 'release build failed' }

Write-Host "" -ForegroundColor Yellow
Write-Host "Next steps:" -ForegroundColor Yellow
Write-Host "  1. Create a GitHub prerelease with tag v$version"
Write-Host "  2. Attach every file from $scriptDir\output"
Write-Host "  3. Mark the release as prerelease; clients use Settings -> Updates -> Beta updates"
