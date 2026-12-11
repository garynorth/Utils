<#
.SYNOPSIS
Rebuilds SampleManagerZombieReaper from this repo and updates the installed service, keeping its config.

.DESCRIPTION
Run from an Administrator PowerShell after "git pull":

    powershell -ExecutionPolicy Bypass -File deploy\upgrade.ps1

The installed appsettings.json (instances, EnableKill) is kept and also backed up to
appsettings.previous.json. The logs folder is kept. The service path is quoted if it is not
already (older installs made with sc.exe from PowerShell lost the quotes).

.PARAMETER PublishDir
Use a folder built elsewhere with "dotnet publish Utils.csproj -c Release -o <dir>" instead of building here.
#>
[CmdletBinding()]
param(
    [string] $InstallDir = (Join-Path $env:ProgramFiles 'SampleManagerZombieReaper'),
    [string] $ServiceName = 'SampleManagerZombieReaper',
    [string] $PublishDir
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1')

Assert-Admin

if (-not (Get-Service $ServiceName -ErrorAction SilentlyContinue)) {
    throw "Service $ServiceName is not installed. Use deploy\install.ps1."
}
$configPath = Join-Path $InstallDir 'appsettings.json'
if (-not (Test-Path $configPath)) { throw "No appsettings.json in '$InstallDir'. Pass -InstallDir." }

if ($PublishDir) {
    Assert-PublishDir $PublishDir
    $source = $PublishDir
} else {
    $source = Invoke-Publish
}

Write-Step "Stopping $ServiceName"
Stop-Service $ServiceName
(Get-Service $ServiceName).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))

Copy-Item $configPath (Join-Path $InstallDir 'appsettings.previous.json') -Force
Write-Host "Config kept; backup at $(Join-Path $InstallDir 'appsettings.previous.json')"

Write-Step "Copying new build to $InstallDir (appsettings.json and logs kept)"
Get-ChildItem $source | Where-Object Name -ne 'appsettings.json' |
    Copy-Item -Destination $InstallDir -Recurse -Force

Repair-ServiceImagePath $ServiceName (Join-Path $InstallDir 'SampleManagerZombieReaper.exe')

Write-Step "Starting $ServiceName"
Start-Service $ServiceName
Wait-ServiceRunning $ServiceName $InstallDir

if (-not $PublishDir) { Remove-Item $source -Recurse -Force -ErrorAction SilentlyContinue }
