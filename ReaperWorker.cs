using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Utils;

/// <summary>
/// Scans for idle SampleManagerServerHost.exe processes and kills those that
/// have been idle for the configured interval and have no live smp -users session.
/// </summary>
public sealed class ReaperWorker : BackgroundService
{
    private static readonly TimeSpan KillWaitTimeout = TimeSpan.FromSeconds(10);

    private readonly ReaperOptions m_Options;
    private readonly ProcessSampler m_Sampler;
    private readonly SmpUsersClient m_Smp;
    private readonly IdleTracker m_Tracker;
    private readonly ILogger<ReaperWorker> m_Logger;

    public ReaperWorker(
        IOptions<ReaperOptions> options,
        ProcessSampler sampler,
        SmpUsersClient smp,
        TimeProvider time,
        ILogger<ReaperWorker> logger)
    {
        m_Options = options.Value;
        m_Sampler = sampler;
        m_Smp = smp;
        m_Logger = logger;
        m_Tracker = new IdleTracker(time, m_Options.CpuThresholdMs, m_Options.IoThresholdBytes);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        m_Logger.LogWarning(
            "SampleManager zombie reaper starting. Process={Process}, Instance={Instance}, IdleInterval={Idle}, " +
            "ScanInterval={Scan}, CpuThresholdMs={Cpu}, IoThresholdBytes={Io}, EnableKill={Kill}",
            m_Options.ProcessName, m_Options.InstanceName, m_Options.IdleInterval, m_Options.ScanInterval,
            m_Options.CpuThresholdMs, m_Options.IoThresholdBytes, m_Options.EnableKill);

        using var timer = new PeriodicTimer(m_Options.ScanInterval);

        do
        {
            try
            {
                await ScanAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                m_Logger.LogError(e, "Scan failed.");
            }
        }
        while (await WaitForNextTickAsync(timer, stoppingToken));

        m_Logger.LogWarning("SampleManager zombie reaper stopping.");
    }

    private static async Task<bool> WaitForNextTickAsync(PeriodicTimer timer, CancellationToken token)
    {
        try
        {
            return await timer.WaitForNextTickAsync(token);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private async Task ScanAsync(CancellationToken cancellationToken)
    {
        m_Tracker.Update(m_Sampler.Sample(m_Options.ProcessName));

        List<IdleProcess> idle = m_Tracker.GetIdle(m_Options.IdleInterval);
        m_Logger.LogDebug("Scan: tracking {Tracked} process(es), {Idle} idle past the interval.",
            m_Tracker.TrackedCount, idle.Count);

        if (idle.Count == 0)
            return;

        HashSet<int> activePids;
        try
        {
            activePids = await m_Smp.GetActivePidsAsync(cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            m_Logger.LogWarning(e, "smp -users failed; no processes will be killed this scan.");
            return;
        }

        foreach (IdleProcess candidate in idle)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (activePids.Contains(candidate.ProcessId))
            {
                Report(candidate, "ActiveSession", LogLevel.Debug);
                continue;
            }

            await HandleZombieAsync(candidate, cancellationToken);
        }
    }

    private async Task HandleZombieAsync(IdleProcess candidate, CancellationToken cancellationToken)
    {
        Process process;
        try
        {
            process = Process.GetProcessById(candidate.ProcessId);
        }
        catch (ArgumentException)
        {
            Report(candidate, "AlreadyExited", LogLevel.Information);
            return;
        }

        using (process)
        {
            try
            {
                if (process.HasExited)
                {
                    Report(candidate, "AlreadyExited", LogLevel.Information);
                    return;
                }

                if (process.StartTime != candidate.StartTime)
                {
                    Report(candidate, "PidReused", LogLevel.Information);
                    return;
                }

                if (!m_Options.EnableKill)
                {
                    Report(candidate, "DryRun", LogLevel.Warning);
                    return;
                }

                // Final session check immediately before termination.
                HashSet<int> latest;
                try
                {
                    latest = await m_Smp.GetActivePidsAsync(cancellationToken);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    m_Logger.LogWarning(e, "Final smp -users check failed for PID {Pid}; not killing.", candidate.ProcessId);
                    return;
                }

                if (latest.Contains(candidate.ProcessId))
                {
                    Report(candidate, "ActiveSession", LogLevel.Information);
                    return;
                }

                process.Kill();

                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                waitCts.CancelAfter(KillWaitTimeout);
                try
                {
                    await process.WaitForExitAsync(waitCts.Token);
                    Report(candidate, "Killed", LogLevel.Warning);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    Report(candidate, "KillRequested", LogLevel.Warning);
                }
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                m_Logger.LogError("Action=KillFailed PID={Pid} Start={Start:yyyy-MM-dd HH:mm:ss} IdleMinutes={Idle:F1}: {Message}",
                    candidate.ProcessId, candidate.StartTime, candidate.IdleFor.TotalMinutes, e.Message);
            }
        }
    }

    private void Report(IdleProcess candidate, string action, LogLevel level)
    {
        m_Logger.Log(level,
            "Action={Action} Process={Process} PID={Pid} Start={Start:yyyy-MM-dd HH:mm:ss} IdleMinutes={Idle:F1}",
            action, m_Options.ProcessName, candidate.ProcessId, candidate.StartTime, candidate.IdleFor.TotalMinutes);
    }
}
