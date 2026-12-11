using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Utils;

/// <summary>
/// Scans for idle SampleManagerServerHost.exe processes and kills those that have been idle for
/// the configured interval and have no live smp -users session. Each process is assigned to an
/// instance by the folder its executable runs from; each instance has its own idle tracker and
/// its own smp check, and processes outside every configured folder are never touched.
/// </summary>
public sealed class ReaperWorker : BackgroundService
{
    private static readonly TimeSpan KillWaitTimeout = TimeSpan.FromSeconds(10);

    private readonly ReaperOptions m_Options;
    private readonly List<InstanceSettings> m_Instances;
    private readonly InstanceResolver m_Resolver;
    private readonly Dictionary<string, IdleTracker> m_Trackers;
    private readonly ProcessSampler m_Sampler;
    private readonly SmpUsersClient m_Smp;
    private readonly ILogger<ReaperWorker> m_Logger;

    // Processes outside every configured instance, already logged once.
    private readonly HashSet<(int Pid, DateTime Start)> m_ReportedUnmatched = new();

    public ReaperWorker(
        IOptions<ReaperOptions> options,
        ProcessSampler sampler,
        SmpUsersClient smp,
        TimeProvider time,
        ILogger<ReaperWorker> logger)
    {
        m_Options = options.Value;
        m_Instances = m_Options.ResolveInstances();
        m_Resolver = new InstanceResolver(m_Instances);
        m_Trackers = m_Instances.ToDictionary(
            i => i.Name,
            i => new IdleTracker(time, i.CpuThresholdMs, i.IoThresholdBytes),
            StringComparer.OrdinalIgnoreCase);
        m_Sampler = sampler;
        m_Smp = smp;
        m_Logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        m_Logger.LogWarning(
            "SampleManager zombie reaper starting. Process={Process}, ScanInterval={Scan}, Instances={Count}",
            m_Options.ProcessName, m_Options.ScanInterval, m_Instances.Count);
        foreach (InstanceSettings i in m_Instances)
        {
            m_Logger.LogWarning(
                "Instance={Instance} ExeFolder={Folder} IdleInterval={Idle} CpuThresholdMs={Cpu} " +
                "IoThresholdBytes={Io} EnableKill={Kill}",
                i.Name, i.ExeFolder, i.IdleInterval, i.CpuThresholdMs, i.IoThresholdBytes, i.EnableKill);
        }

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
        // Every instance gets a list, even an empty one, so its tracker forgets exited processes.
        Dictionary<string, List<ProcessSample>> byInstance = m_Instances.ToDictionary(
            i => i.Name, _ => new List<ProcessSample>(), StringComparer.OrdinalIgnoreCase);
        var unmatchedSeen = new HashSet<(int, DateTime)>();

        foreach (ProcessSample sample in m_Sampler.Sample(m_Options.ProcessName))
        {
            InstanceSettings? instance = m_Resolver.Resolve(sample.ImagePath);
            if (instance != null)
            {
                byInstance[instance.Name].Add(sample);
                continue;
            }

            var key = (sample.ProcessId, sample.StartTime);
            unmatchedSeen.Add(key);
            if (m_ReportedUnmatched.Add(key))
            {
                m_Logger.LogWarning(
                    "Action=Ignored Process={Process} PID={Pid} Path={Path}: not in any configured instance's ExeFolder; it will not be touched.",
                    m_Options.ProcessName, sample.ProcessId, sample.ImagePath ?? "(unknown)");
            }
        }
        m_ReportedUnmatched.IntersectWith(unmatchedSeen);

        foreach (InstanceSettings instance in m_Instances)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await ScanInstanceAsync(instance, byInstance[instance.Name], cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Isolate instances: a failure in one must not stop the others.
                m_Logger.LogError(e, "Scan failed for instance {Instance}.", instance.Name);
            }
        }
    }

    private async Task ScanInstanceAsync(InstanceSettings instance, List<ProcessSample> samples, CancellationToken cancellationToken)
    {
        IdleTracker tracker = m_Trackers[instance.Name];
        tracker.Update(samples);

        List<IdleProcess> idle = tracker.GetIdle(instance.IdleInterval);
        m_Logger.LogDebug("Scan: Instance={Instance} tracking {Tracked} process(es), {Idle} idle past the interval.",
            instance.Name, tracker.TrackedCount, idle.Count);

        if (idle.Count == 0)
            return;

        HashSet<int> activePids;
        try
        {
            activePids = await m_Smp.GetActivePidsAsync(instance, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            m_Logger.LogWarning(e, "smp -users failed for instance {Instance}; none of its processes will be killed this scan.",
                instance.Name);
            return;
        }

        foreach (IdleProcess candidate in idle)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (activePids.Contains(candidate.ProcessId))
            {
                Report(instance, candidate, "ActiveSession", LogLevel.Debug);
                continue;
            }

            await HandleZombieAsync(instance, candidate, cancellationToken);
        }
    }

    private async Task HandleZombieAsync(InstanceSettings instance, IdleProcess candidate, CancellationToken cancellationToken)
    {
        Process process;
        try
        {
            process = Process.GetProcessById(candidate.ProcessId);
        }
        catch (ArgumentException)
        {
            Report(instance, candidate, "AlreadyExited", LogLevel.Information);
            return;
        }

        using (process)
        {
            try
            {
                if (process.HasExited)
                {
                    Report(instance, candidate, "AlreadyExited", LogLevel.Information);
                    return;
                }

                if (process.StartTime != candidate.StartTime)
                {
                    Report(instance, candidate, "PidReused", LogLevel.Information);
                    return;
                }

                if (!instance.EnableKill)
                {
                    Report(instance, candidate, "DryRun", LogLevel.Warning);
                    return;
                }

                // Final session check immediately before termination.
                HashSet<int> latest;
                try
                {
                    latest = await m_Smp.GetActivePidsAsync(instance, cancellationToken);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    m_Logger.LogWarning(e, "Final smp -users check failed for instance {Instance} PID {Pid}; not killing.",
                        instance.Name, candidate.ProcessId);
                    return;
                }

                if (latest.Contains(candidate.ProcessId))
                {
                    Report(instance, candidate, "ActiveSession", LogLevel.Information);
                    return;
                }

                process.Kill();

                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                waitCts.CancelAfter(KillWaitTimeout);
                try
                {
                    await process.WaitForExitAsync(waitCts.Token);
                    Report(instance, candidate, "Killed", LogLevel.Warning);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    Report(instance, candidate, "KillRequested", LogLevel.Warning);
                }
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                m_Logger.LogError("Action=KillFailed Instance={Instance} PID={Pid} Start={Start:yyyy-MM-dd HH:mm:ss} IdleMinutes={Idle:F1}: {Message}",
                    instance.Name, candidate.ProcessId, candidate.StartTime, candidate.IdleFor.TotalMinutes, e.Message);
            }
        }
    }

    private void Report(InstanceSettings instance, IdleProcess candidate, string action, LogLevel level)
    {
        m_Logger.Log(level,
            "Action={Action} Instance={Instance} Process={Process} PID={Pid} Start={Start:yyyy-MM-dd HH:mm:ss} IdleMinutes={Idle:F1}",
            action, instance.Name, m_Options.ProcessName, candidate.ProcessId, candidate.StartTime, candidate.IdleFor.TotalMinutes);
    }
}
