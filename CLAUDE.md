# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Overview

Despite the folder/project name `Utils`, this repo builds **SampleManagerZombieReaper**: a .NET 8 Windows service (`net8.0-windows`, Worker SDK) that kills zombie `SampleManagerServerHost.exe` processes on a Thermo SampleManager LIMS application server. One service covers every instance listed in `Reaper:Instances`.

A process is killed only when **both** hold:
1. **Idle** – its CPU time and I/O byte counters have not grown beyond small per-scan thresholds for `IdleInterval`.
2. **No live session** – its PID is not listed as a `Foreground` session by its own instance's `smp.exe -users -instance <instance>`.

Rule 2 is what protects idle-but-logged-in users; never weaken it. If `smp -users` fails or times out, that instance kills nothing this scan.

A process belongs to an instance only if its executable's directory is **exactly** that instance's `ExeFolder` (`InstanceResolver`). Processes in any other folder are logged once as `Action=Ignored` and never touched. This matters because every instance's host has the same process name, and smp only lists sessions for the instance it is asked about: without the folder match, a logged-in user of instance B would look like a zombie to instance A. Each instance has its own folder; instances never share one (confirmed by the user, and validation rejects shared folders).

This folder is its own git repo. Sibling folders (`../Customization`, `../ENH`, `../SampleManagerCore`, `../SampleManagerPlugins`) are separate solutions. `../OrphanProcessCleanupTask.cs` is an earlier in-SampleManager batch-task version of the same idea that this service's smp parsing and kill-safety model were ported from.

## Commands

```
dotnet build Utils.slnx
dotnet test Utils.slnx
dotnet test Utils.slnx --filter "FullyQualifiedName~IdleTrackerTests"   # single class
```

Console run (settings overridable via env vars, `Reaper__<Setting>`):
```
Reaper__EnableKill=false Reaper__IdleInterval=00:00:10 Reaper__ScanInterval=00:00:05 ./bin/Debug/net8.0-windows/SampleManagerZombieReaper.exe
```
Without elevation, the real server host (running in session 0 under the SampleManager service) gives "Access is denied". For an end-to-end test, copy `PING.EXE` to e.g. `ReaperTestHost.exe`, run it with `-n 200 127.0.0.1`, and set `Reaper__ProcessName=ReaperTestHost`. The copy must sit in a configured `ExeFolder` (override with `Reaper__Instances__0__Name` / `Reaper__Instances__0__ExeFolder`) next to an `smp.exe`. A fake smp that prints the real column layout lets you test multi-instance cases and `ActiveSession` protection without touching the real server.

Deploy with the scripts in `deploy/` (Windows PowerShell 5.1, run from an Administrator PowerShell on the app server):
```
powershell -ExecutionPolicy Bypass -File deploy\install.ps1 -ListInstances            # no admin; checks smp per instance
powershell -ExecutionPolicy Bypass -File deploy\install.ps1 -Instances QUIDEL,AMGEN    # build + install, always EnableKill=false
powershell -ExecutionPolicy Bypass -File deploy\upgrade.ps1                            # after git pull; keeps appsettings.json and logs
powershell -ExecutionPolicy Bypass -File deploy\uninstall.ps1 [-KeepFiles]
```
Installs to `C:\Program Files\SampleManagerZombieReaper` (admin-only, since the service runs as LocalSystem). The repo's `appsettings.json` lists QUIDEL with `EnableKill: true`; install.ps1 rewrites the installed copy per server, and upgrade.ps1 never overwrites it. Register the service with `New-Service`, not `sc.exe create`: PowerShell 5.1 drops the embedded quotes, leaving an unquoted path with spaces (upgrade.ps1 repairs this). `-PublishDir` lets a server without the .NET 8 SDK use a build made elsewhere.

Run as LocalSystem (or an admin account) so it can read/kill processes in other sessions and run `smp.exe`. One service per application-server node; only local processes are inspected. Logs go to the Windows Application event log (source `SampleManagerZombieReaper`; registering it needs admin, so non-elevated console runs silently skip it) and to a daily text file `logs\reaper-YYYYMMDD.log` next to the exe (`FileLogger.cs`, `Logging:File` section: `Directory`, `RetainDays`, default 30).

## Architecture

- `ReaperWorker` (BackgroundService): runs one scan per `ScanInterval`. Each scan samples processes, updates `IdleTracker`, and calls smp only if something is idle past the interval. For each candidate with no session it re-opens the PID, checks the start time is unchanged, re-runs smp immediately before `Kill()`, and logs `Action=Killed|DryRun|ActiveSession|PidReused|AlreadyExited|KillRequested|KillFailed`.
- `ProcessSampler`: reads `TotalProcessorTime` and `GetProcessIoCounters` (kernel32 `LibraryImport`, which is why `AllowUnsafeBlocks` is on). It warns once per unreadable PID.
- `IdleTracker`: pure logic, keyed by `(PID, StartTime)` so reused PIDs reset. Uses `TimeProvider`, so tests use `FakeTimeProvider`. State is in memory only: a restart resets idle clocks, which is deliberately conservative.
- `SmpUsersClient`: runs smp and parses it. The ID column is fixed-width at chars 71–78, but real lines are only 79 chars, so don't require a full-width line. The regex fallback scans right-to-left so the leading Count column isn't taken as a PID. A real output sample is in `Utils.Tests/SmpUsersParsingTests.cs`.
- `ReaperOptions` / `appsettings.json` (`Reaper` section): ProcessName, IdleInterval, ScanInterval, CpuThresholdMs, IoThresholdBytes, SmpTimeout, EnableKill, and `Instances` (each `Name` + `ExeFolder`, which must hold `smp.exe`; each can override EnableKill, IdleInterval, CpuThresholdMs, IoThresholdBytes). `ResolveInstances()` applies defaults into `InstanceSettings`. Invalid config makes the service exit with code 1 at startup and log the errors.
- `InstanceResolver`: maps a process's image path (from `QueryFullProcessImageName` in `ProcessSampler`) to its instance by exact folder match. `ReaperWorker` keeps one `IdleTracker` per instance and calls each instance's own smp; an exception in one instance is logged and the others still run.

## Layout gotcha

`Utils.Tests/` sits inside the main project folder. `Utils.csproj` explicitly removes `Utils.Tests\**` from its Compile/Content/None globs. Keep that if you move or add files.
