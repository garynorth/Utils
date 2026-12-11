using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace Utils;

/// <summary>One point-in-time reading of a process's activity counters.</summary>
public sealed record ProcessSample(int ProcessId, DateTime StartTime, TimeSpan CpuTime, ulong IoBytes);

/// <summary>
/// Reads CPU time and I/O counters for every local process with a given name.
/// </summary>
public sealed partial class ProcessSampler
{
    private readonly ILogger<ProcessSampler> m_Logger;

    // PIDs already warned about, so an unreadable process logs once rather than every scan.
    private readonly HashSet<int> m_Warned = new();

    public ProcessSampler(ILogger<ProcessSampler> logger)
    {
        m_Logger = logger;
    }

    public List<ProcessSample> Sample(string processName)
    {
        var samples = new List<ProcessSample>();
        var present = new HashSet<int>();

        foreach (Process process in Process.GetProcessesByName(processName))
        {
            present.Add(SafeId(process));
            try
            {
                if (process.HasExited)
                    continue;

                samples.Add(new ProcessSample(
                    process.Id,
                    process.StartTime,
                    process.TotalProcessorTime,
                    GetIoBytes(process)));
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                if (m_Warned.Add(SafeId(process)))
                    m_Logger.LogWarning("Unable to sample {ProcessName} PID {Pid}: {Message}",
                        processName, SafeId(process), e.Message);
            }
            finally
            {
                process.Dispose();
            }
        }

        m_Warned.IntersectWith(present);
        return samples;
    }

    private static ulong GetIoBytes(Process process)
    {
        if (!GetProcessIoCounters(process.SafeHandle, out IoCounters counters))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

        return counters.ReadTransferCount + counters.WriteTransferCount + counters.OtherTransferCount;
    }

    private static int SafeId(Process process)
    {
        try { return process.Id; }
        catch { return -1; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessIoCounters(
        Microsoft.Win32.SafeHandles.SafeProcessHandle hProcess, out IoCounters lpIoCounters);
}
