<#
.SYNOPSIS
Builds the custom Wisp Windows installer without Inno Setup.

.DESCRIPTION
Compiles a small .NET Framework WinForms setup with the OTA ZIP embedded as a
resource. The installer supports /VERYSILENT, /SILENT, /DIR= and the flags used
by the built-in updater.
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Runtime = 'win-x64',
    [Parameter(Mandatory = $true)][string]$ZipPath,
    [Parameter(Mandatory = $true)][string]$OutputDir
)

$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$customDir = Join-Path $scriptDir 'Custom'
$source = Join-Path $customDir 'WispInstaller.cs'
$manifest = Join-Path $customDir 'app.manifest'
$icon = Join-Path $scriptDir 'Resources\wisp.ico'
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'

if (-not (Test-Path $csc)) { throw "C# compiler not found: $csc" }
if (-not (Test-Path $ZipPath)) { throw "Payload ZIP not found: $ZipPath" }

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$installerName = "Wisp-Setup-v$Version-$Runtime.exe"
$installerPath = Join-Path $OutputDir $installerName
if (Test-Path $installerPath) { Remove-Item -Force $installerPath }

Write-Host "==> Building custom installer: $installerPath" -ForegroundColor Cyan
& $csc /nologo /target:winexe /platform:x64 /optimize+ `
    "/out:$installerPath" `
    "/resource:$ZipPath,WispInstaller_payload.zip" `
    /reference:System.dll `
    /reference:System.Core.dll `
    /reference:System.Drawing.dll `
    /reference:System.Windows.Forms.dll `
    /reference:System.IO.Compression.dll `
    /reference:System.IO.Compression.FileSystem.dll `
    /reference:Microsoft.CSharp.dll `
    "/win32manifest:$manifest" `
    "/win32icon:$icon" `
    $source

if ($LASTEXITCODE -ne 0) { throw "Custom installer compilation failed." }
if (-not (Test-Path $installerPath)) { throw "Installer was not produced." }

$hash = (Get-FileHash $installerPath -Algorithm SHA256).Hash.ToLowerInvariant()
$shaPath = "$installerPath.sha256"
Set-Content -Path $shaPath -Value "$hash  $installerName" -Encoding ascii
$sizeMb = [math]::Round((Get-Item $installerPath).Length / 1MB, 1)
Write-Host "==> Custom installer ready: $installerPath ($sizeMb MB)" -ForegroundColor Green
Write-Host "    sha256: $hash" -ForegroundColor Green
