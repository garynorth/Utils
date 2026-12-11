<#
.SYNOPSIS
Builds SampleManagerZombieReaper from this repo and installs it as a Windows service in dry-run mode.

.DESCRIPTION
Run on the SampleManager application server. List the instances first (no admin needed),
then install the ones you want from an Administrator PowerShell:

    powershell -ExecutionPolicy Bypass -File deploy\install.ps1 -ListInstances
    powershell -ExecutionPolicy Bypass -File deploy\install.ps1 -Instances QUIDEL,AMGEN

The service is always installed with EnableKill=false: it only logs what it would kill.
Review the log, then set "EnableKill": true in <InstallDir>\appsettings.json and run
Restart-Service SampleManagerZombieReaper.

Needs the .NET 8 SDK (to build), or -PublishDir pointing at a folder built elsewhere with
"dotnet publish Utils.csproj -c Release -o <dir>" (the server then only needs the .NET 8 runtime).

.PARAMETER Instances
Instance names to cover. Each one's ExeFolder is <ServerRoot>\<Name>\Exe.

.PARAMETER ListInstances
Only list the instances found under ServerRoot and check that smp answers for each. Changes nothing.
#>
[CmdletBinding(DefaultParameterSetName = 'Install')]
param(
    [Parameter(ParameterSetName = 'Install', Mandatory = $true)]
    [string[]] $Instances,

    [Parameter(ParameterSetName = 'List', Mandatory = $true)]
    [switch] $ListInstances,

    [string] $ServerRoot = 'C:\Thermo\SampleManager\Server',

    [Parameter(ParameterSetName = 'Install')]
    [string] $InstallDir = (Join-Path $env:ProgramFiles 'SampleManagerZombieReaper'),

    [Parameter(ParameterSetName = 'Install')]
    [string] $ServiceName = 'SampleManagerZombieReaper',

    [Parameter(ParameterSetName = 'Install')]
    [string] $PublishDir
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1')

if ($ListInstances) {
    $found = @(Find-Instances $ServerRoot)
    if ($found.Count -eq 0) { throw "No instances with Exe\smp.exe found under $ServerRoot." }
    Write-Step "Checking smp -users for $($found.Count) instance(s) under $ServerRoot (up to 30 s each)"
    $found | ForEach-Object { Test-SmpInstance $_ (Join-Path $ServerRoot "$_\Exe") } | Format-Table -AutoSize
    Write-Host 'OK and NotRunning are fine to install. Timeout/Error: the reaper skips kills for that instance while smp fails.'
    return
}

Assert-Admin

if (Get-Service $ServiceName -ErrorAction SilentlyContinue) {
    throw "Service $ServiceName already exists. Use deploy\upgrade.ps1 to update it, or deploy\uninstall.ps1 first."
}

# 1. Check the requested instances before building anything.
$names = Split-InstanceNames $Instances
if ($names.Count -eq 0) { throw 'No instance names given.' }
Write-Step "Checking smp -users for: $($names -join ', ')"
$results = @($names | ForEach-Object { Test-SmpInstance $_ (Join-Path $ServerRoot "$_\Exe") })
$results | Format-Table -AutoSize
$missing = @($results | Where-Object Status -eq 'Missing')
if ($missing.Count -gt 0) {
    throw "No smp.exe for: $(($missing | ForEach-Object Instance) -join ', '). Check the names with -ListInstances."
}

# 2. Build (or use a prebuilt folder) and copy into place.
if ($PublishDir) {
    Assert-PublishDir $PublishDir
    $source = $PublishDir
} else {
    $source = Invoke-Publish
}

Write-Step "Copying to $InstallDir"
New-Item -ItemType Directory -Force $InstallDir | Out-Null
Copy-Item -Path (Join-Path $source '*') -Destination $InstallDir -Recurse -Force

# 3. Write this server's config: its instances, and always dry run.
$configPath = Join-Path $InstallDir 'appsettings.json'
$cfg = Get-Content $configPath -Raw | ConvertFrom-Json
$cfg.Reaper.EnableKill = $false
$cfg.Reaper.Instances = @($names | ForEach-Object {
    [ordered]@{ Name = $_; ExeFolder = (Join-Path $ServerRoot "$_\Exe") }
})
$cfg | ConvertTo-Json -Depth 10 | Set-Content $configPath -Encoding UTF8
Assert-DryRunConfig $configPath
Write-Host "Wrote $configPath (EnableKill=false, $($names.Count) instance(s))"

# 4. Register the event log source and the service.
if (-not [Diagnostics.EventLog]::SourceExists($script:EventSource)) {
    New-EventLog -LogName Application -Source $script:EventSource
}

Write-Step "Creating service $ServiceName (LocalSystem, automatic start)"
$exe = Join-Path $InstallDir 'SampleManagerZombieReaper.exe'
New-Service -Name $ServiceName -BinaryPathName "`"$exe`"" -DisplayName 'SampleManager Zombie Reaper' `
    -Description 'Kills idle SampleManagerServerHost.exe processes that have no live smp -users session.' `
    -StartupType Automatic | Out-Null
Repair-ServiceImagePath $ServiceName $exe
# Restart after a crash: twice, 1 minute apart; the failure count resets daily.
& sc.exe failure $ServiceName reset= 86400 actions= restart/60000/restart/60000// | Out-Null

Start-Service $ServiceName
Wait-ServiceRunning $ServiceName $InstallDir

if (-not $PublishDir) { Remove-Item $source -Recurse -Force -ErrorAction SilentlyContinue }

Write-Host ''
Write-Host 'Installed in DRY RUN mode. Review Action=DryRun and Action=Ignored lines in the log, then set'
Write-Host "`"EnableKill`": true in $configPath and run: Restart-Service $ServiceName"
