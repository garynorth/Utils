<#
.SYNOPSIS
Stops and removes the SampleManagerZombieReaper service and its install folder.

.DESCRIPTION
Run from an Administrator PowerShell:

    powershell -ExecutionPolicy Bypass -File deploy\uninstall.ps1             # removes everything
    powershell -ExecutionPolicy Bypass -File deploy\uninstall.ps1 -KeepFiles  # keeps config and logs

The event log source is left registered so past entries stay readable.
#>
[CmdletBinding()]
param(
    [string] $InstallDir = (Join-Path $env:ProgramFiles 'SampleManagerZombieReaper'),
    [string] $ServiceName = 'SampleManagerZombieReaper',
    [switch] $KeepFiles
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1')

Assert-Admin

$svc = Get-Service $ServiceName -ErrorAction SilentlyContinue
if ($svc) {
    if ($svc.Status -ne 'Stopped') {
        Write-Step "Stopping $ServiceName"
        Stop-Service $ServiceName
        $svc.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
    }
    & sc.exe delete $ServiceName | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "sc delete failed (exit code $LASTEXITCODE)." }
    Write-Host "Service $ServiceName removed."
} else {
    Write-Host "Service $ServiceName is not installed."
}

if ($KeepFiles) {
    Write-Host "Kept $InstallDir."
} elseif (Test-Path $InstallDir) {
    # Guard against a mistyped -InstallDir such as C:\Program Files.
    if (-not (Test-Path (Join-Path $InstallDir 'SampleManagerZombieReaper.exe'))) {
        throw "'$InstallDir' does not contain SampleManagerZombieReaper.exe; not deleting it."
    }
    Remove-Item $InstallDir -Recurse -Force
    Write-Host "Removed $InstallDir."
}
