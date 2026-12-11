# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Overview

Despite the folder/project name `Utils`, this repo builds **SampleManagerZombieReaper**: a .NET 8 Windows service (`net8.0-windows`, Worker SDK) that kills zombie `SampleManagerServerHost.exe` processes on a Thermo SampleManager LIMS application server (QUIDEL instance).

A process is killed only when **both** hold:
1. **Idle** – its CPU time and I/O byte counters have not grown beyond small per-scan thresholds for `IdleInterval`.
2. **No live session** – its PID is not listed as a `Foreground` session by `smp.exe -users -instance <instance>`.

Rule 2 is what protects idle-but-logged-in users; never weaken it. If `smp -users` fails or times out, the scan kills nothing.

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
Without elevation, the real server host (running in session 0 under the SampleManager service) gives "Access is denied". For an end-to-end test, copy `PING.EXE` to e.g. `ReaperTestHost.exe`, run it with `-n 200 127.0.0.1`, and set `Reaper__ProcessName=ReaperTestHost`. smp won't list it, so it gets killed.

Deploy (elevated):
```
dotnet publish -c Release -o <dir>
sc.exe create SampleManagerZombieReaper binPath= "<dir>\SampleManagerZombieReaper.exe" start= auto
sc.exe start SampleManagerZombieReaper
```
Run as LocalSystem (or an admin account) so it can read/kill processes in other sessions and run `smp.exe`. One service per application-server node; only local processes are inspected. Logs go to the Windows Application event log (source `SampleManagerZombieReaper`; registering it needs admin, so non-elevated console runs silently skip it) and to a daily text file `logs\reaper-YYYYMMDD.log` next to the exe (`FileLogger.cs`, `Logging:File` section: `Directory`, `RetainDays`, default 30).

## Architecture

- `ReaperWorker` (BackgroundService): runs one scan per `ScanInterval`. Each scan samples processes, updates `IdleTracker`, and calls smp only if something is idle past the interval. For each candidate with no session it re-opens the PID, checks the start time is unchanged, re-runs smp immediately before `Kill()`, and logs `Action=Killed|DryRun|ActiveSession|PidReused|AlreadyExited|KillRequested|KillFailed`.
- `ProcessSampler`: reads `TotalProcessorTime` and `GetProcessIoCounters` (kernel32 `LibraryImport`, which is why `AllowUnsafeBlocks` is on). It warns once per unreadable PID.
- `IdleTracker`: pure logic, keyed by `(PID, StartTime)` so reused PIDs reset. Uses `TimeProvider`, so tests use `FakeTimeProvider`. State is in memory only: a restart resets idle clocks, which is deliberately conservative.
- `SmpUsersClient`: runs smp and parses it. The ID column is fixed-width at chars 71–78, but real lines are only 79 chars, so don't require a full-width line. The regex fallback scans right-to-left so the leading Count column isn't taken as a PID. A real output sample is in `Utils.Tests/SmpUsersParsingTests.cs`.
- `ReaperOptions` / `appsettings.json` (`Reaper` section): ProcessName, IdleInterval, ScanInterval, CpuThresholdMs, IoThresholdBytes, SmpExePath, InstanceName, SmpTimeout, EnableKill. Invalid config makes the service exit with code 1 at startup and log the errors.

## Layout gotcha

`Utils.Tests/` sits inside the main project folder. `Utils.csproj` explicitly removes `Utils.Tests\**` from its Compile/Content/None globs. Keep that if you move or add files.
