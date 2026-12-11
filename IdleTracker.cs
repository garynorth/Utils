namespace Utils;

/// <summary>A process that has been idle for at least the configured interval.</summary>
public sealed record IdleProcess(int ProcessId, DateTime StartTime, DateTimeOffset IdleSince, TimeSpan IdleFor);

/// <summary>
/// Tracks how long each process has shown no meaningful CPU or I/O activity.
/// Pure logic: no OS calls, time supplied by a <see cref="TimeProvider"/>.
/// </summary>
public sealed class IdleTracker
{
    private readonly TimeProvider m_Time;
    private readonly TimeSpan m_CpuThreshold;
    private readonly ulong m_IoThreshold;
    private readonly Dictionary<(int Pid, DateTime Start), Entry> m_Entries = new();

    public IdleTracker(TimeProvider time, double cpuThresholdMs, long ioThresholdBytes)
    {
        m_Time = time;
        m_CpuThreshold = TimeSpan.FromMilliseconds(cpuThresholdMs);
        m_IoThreshold = (ulong)Math.Max(0, ioThresholdBytes);
    }

    public int TrackedCount => m_Entries.Count;

    /// <summary>
    /// Records a new set of samples. Processes absent from <paramref name="samples"/>
    /// are forgotten. A process seen for the first time starts its idle clock now.
    /// </summary>
    public void Update(IEnumerable<ProcessSample> samples)
    {
        DateTimeOffset now = m_Time.GetUtcNow();
        var seen = new HashSet<(int, DateTime)>();

        foreach (ProcessSample sample in samples)
        {
            var key = (sample.ProcessId, sample.StartTime);
            seen.Add(key);

            if (!m_Entries.TryGetValue(key, out Entry? entry))
            {
                m_Entries[key] = new Entry(sample, now);
                continue;
            }

            bool cpuActive = sample.CpuTime - entry.Last.CpuTime > m_CpuThreshold;
            // Counters only grow for a given process; guard against wrap/odd readings anyway.
            bool ioActive = sample.IoBytes >= entry.Last.IoBytes
                ? sample.IoBytes - entry.Last.IoBytes > m_IoThreshold
                : true;

            if (cpuActive || ioActive)
                entry.IdleSince = now;

            entry.Last = sample;
        }

        foreach (var key in m_Entries.Keys.Where(k => !seen.Contains(k)).ToList())
            m_Entries.Remove(key);
    }

    /// <summary>Processes that have been idle for at least <paramref name="interval"/>.</summary>
    public List<IdleProcess> GetIdle(TimeSpan interval)
    {
        DateTimeOffset now = m_Time.GetUtcNow();

        return m_Entries
            .Select(kv => new IdleProcess(kv.Key.Pid, kv.Key.Start, kv.Value.IdleSince, now - kv.Value.IdleSince))
            .Where(p => p.IdleFor >= interval)
            .OrderBy(p => p.ProcessId)
            .ToList();
    }

    private sealed class Entry
    {
        public Entry(ProcessSample last, DateTimeOffset idleSince)
        {
            Last = last;
            IdleSince = idleSince;
        }

        public ProcessSample Last { get; set; }
        public DateTimeOffset IdleSince { get; set; }
    }
}
