# Shared helpers for install.ps1, upgrade.ps1 and uninstall.ps1. Windows PowerShell 5.1 compatible.

$script:DefaultServiceName = 'SampleManagerZombieReaper'
$script:EventSource = 'SampleManagerZombieReaper'   # fixed in Program.cs
$script:RepoRoot = Split-Path -Parent $PSScriptRoot

function Assert-Admin {
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Run this script from an Administrator PowerShell.'
    }
}

function Write-Step([string]$Text) {
    Write-Host ''
    Write-Host "== $Text" -ForegroundColor Cyan
}

# Builds the service from this repo into a fresh temp folder and returns its path.
function Invoke-Publish {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        throw 'dotnet was not found. Install the .NET 8 SDK, or build elsewhere and pass -PublishDir.'
    }
    $out = Join-Path ([IO.Path]::GetTempPath()) ('ZombieReaper-publish-' + [Guid]::NewGuid().ToString('N'))
    Write-Step "Building $script:RepoRoot\Utils.csproj (Release)"
    # Out-Host keeps the build output out of this function's return value.
    & dotnet publish (Join-Path $script:RepoRoot 'Utils.csproj') -c Release -o $out --nologo | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed (exit code $LASTEXITCODE)." }
    return $out
}

function Assert-PublishDir([string]$Dir) {
    foreach ($f in 'SampleManagerZombieReaper.exe', 'appsettings.json') {
        if (-not (Test-Path (Join-Path $Dir $f))) { throw "$f not found in '$Dir'. Is this a publish folder?" }
    }
}

# Turns "-Instances A,B" (which powershell -File passes as one string "A,B") into a clean list.
function Split-InstanceNames([string[]]$Names) {
    $list = New-Object System.Collections.Generic.List[string]
    foreach ($n in $Names) {
        foreach ($part in ($n -split ',')) {
            $t = $part.Trim()
            if ($t -and -not ($list -contains $t)) { $list.Add($t) }
        }
    }
    return ,$list.ToArray()
}

# Instance folders under ServerRoot that contain Exe\smp.exe.
function Find-Instances([string]$ServerRoot) {
    if (-not (Test-Path $ServerRoot)) { throw "Server root '$ServerRoot' does not exist. Pass -ServerRoot." }
    Get-ChildItem -Path $ServerRoot -Directory |
        Where-Object { Test-Path (Join-Path $_.FullName 'Exe\smp.exe') } |
        ForEach-Object { $_.Name }
}

# Runs "smp -users -instance <Name>" with a timeout and classifies the result.
function Test-SmpInstance([string]$Name, [string]$ExeFolder, [int]$TimeoutSeconds = 30) {
    $smp = Join-Path $ExeFolder 'smp.exe'
    if (-not (Test-Path $smp)) {
        return [pscustomobject]@{ Instance = $Name; Status = 'Missing'; Detail = "smp.exe not found in $ExeFolder" }
    }

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $smp
    $psi.Arguments = "-users -instance `"$Name`""
    $psi.WorkingDirectory = $ExeFolder
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true

    $p = [System.Diagnostics.Process]::Start($psi)
    $stdout = $p.StandardOutput.ReadToEndAsync()
    $stderr = $p.StandardError.ReadToEndAsync()
    if (-not $p.WaitForExit($TimeoutSeconds * 1000)) {
        try { $p.Kill() } catch { }
        return [pscustomobject]@{ Instance = $Name; Status = 'Timeout'; Detail = "no answer in $TimeoutSeconds s; the reaper will skip kills for this instance while it hangs" }
    }
    $text = $stdout.Result + $stderr.Result

    if ($p.ExitCode -eq 0) {
        $fg = @($text -split "`r?`n" | Where-Object { $_ -match 'Foreground' }).Count
        return [pscustomobject]@{ Instance = $Name; Status = 'OK'; Detail = "$fg foreground session(s)" }
    }
    if ($text -match 'Lock Daemon') {
        return [pscustomobject]@{ Instance = $Name; Status = 'NotRunning'; Detail = 'lock daemon not reachable (instance stopped?)' }
    }
    $first = ($text -split "`r?`n" | Where-Object { $_.Trim() } | Select-Object -First 1)
    return [pscustomobject]@{ Instance = $Name; Status = 'Error'; Detail = "exit $($p.ExitCode): $first" }
}

# Throws if EnableKill is true anywhere in the config file.
function Assert-DryRunConfig([string]$Path) {
    $cfg = Get-Content $Path -Raw | ConvertFrom-Json
    $values = @($cfg.Reaper.EnableKill) + @($cfg.Reaper.Instances | ForEach-Object { $_.EnableKill } | Where-Object { $null -ne $_ })
    if ($values -contains $true) { throw "EnableKill is true in '$Path'; expected a dry-run config." }
}

# Makes sure the service's ImagePath is quoted. An unquoted path with spaces lets Windows try
# C:\Program.exe first (CWE-428). sc.exe from PowerShell 5.1 silently drops embedded quotes.
function Repair-ServiceImagePath([string]$ServiceName, [string]$ExePath) {
    $key = "HKLM:\SYSTEM\CurrentControlSet\Services\$ServiceName"
    $current = (Get-ItemProperty $key).ImagePath
    $quoted = "`"$ExePath`""
    if ($current -ne $quoted) {
        Set-ItemProperty $key -Name ImagePath -Value $quoted
        Write-Host "Service path set to $quoted (was: $current)"
    }
}

function Wait-ServiceRunning([string]$ServiceName, [string]$InstallDir) {
    Start-Sleep -Seconds 5
    $svc = Get-Service $ServiceName
    Show-ServiceLog $InstallDir
    if ($svc.Status -ne 'Running') {
        throw "Service $ServiceName is $($svc.Status). See the log above and the Application event log (source $script:EventSource)."
    }
    Write-Host "Service $ServiceName is running." -ForegroundColor Green
}

function Show-ServiceLog([string]$InstallDir, [int]$Lines = 15) {
    $log = Get-ChildItem (Join-Path $InstallDir 'logs') -Filter 'reaper-*.log' -ErrorAction SilentlyContinue |
        Sort-Object Name | Select-Object -Last 1
    if ($log) {
        Write-Step "Last lines of $($log.FullName)"
        Get-Content $log.FullName -Tail $Lines
    }
}
