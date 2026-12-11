using Microsoft.Extensions.Time.Testing;

namespace Utils.Tests;

public class IdleTrackerTests
{
    private static readonly DateTime Start = new(2026, 12, 10, 8, 0, 0);
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);

    private readonly FakeTimeProvider m_Time = new(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero));
    private readonly IdleTracker m_Tracker;

    public IdleTrackerTests()
    {
        m_Tracker = new IdleTracker(m_Time, cpuThresholdMs: 500, ioThresholdBytes: 1000);
    }

    private static ProcessSample Sample(int pid, double cpuMs, ulong io, DateTime? start = null) =>
        new(pid, start ?? Start, TimeSpan.FromMilliseconds(cpuMs), io);

    private void Advance(int minutes) => m_Time.Advance(TimeSpan.FromMinutes(minutes));

    [Fact]
    public void QuietProcess_BecomesIdleAfterInterval()
    {
        m_Tracker.Update([Sample(100, 1000, 5000)]);
        Advance(29);
        m_Tracker.Update([Sample(100, 1100, 5500)]);
        Assert.Empty(m_Tracker.GetIdle(Interval));

        Advance(1);
        m_Tracker.Update([Sample(100, 1200, 6000)]);
        IdleProcess idle = Assert.Single(m_Tracker.GetIdle(Interval));
        Assert.Equal(100, idle.ProcessId);
        Assert.Equal(Interval, idle.IdleFor);
    }

    [Fact]
    public void CpuGrowthAboveThreshold_ResetsIdleClock()
    {
        m_Tracker.Update([Sample(100, 0, 0)]);
        Advance(20);
        m_Tracker.Update([Sample(100, 600, 0)]);
        Advance(20);
        m_Tracker.Update([Sample(100, 600, 0)]);

        Assert.Empty(m_Tracker.GetIdle(Interval));
        Advance(10);
        m_Tracker.Update([Sample(100, 600, 0)]);
        Assert.Single(m_Tracker.GetIdle(Interval));
    }

    [Fact]
    public void IoGrowthAboveThreshold_ResetsIdleClock()
    {
        m_Tracker.Update([Sample(100, 0, 0)]);
        Advance(25);
        m_Tracker.Update([Sample(100, 0, 2000)]);
        Advance(25);
        m_Tracker.Update([Sample(100, 0, 2000)]);

        Assert.Empty(m_Tracker.GetIdle(Interval));
    }

    [Fact]
    public void ReusedPid_IsTreatedAsNewProcess()
    {
        m_Tracker.Update([Sample(100, 0, 0)]);
        Advance(40);
        m_Tracker.Update([Sample(100, 0, 0, start: Start.AddHours(1))]);

        Assert.Empty(m_Tracker.GetIdle(Interval));
        Assert.Equal(1, m_Tracker.TrackedCount);
    }

    [Fact]
    public void ExitedProcess_IsForgotten()
    {
        m_Tracker.Update([Sample(100, 0, 0), Sample(200, 0, 0)]);
        m_Tracker.Update([Sample(200, 0, 0)]);

        Assert.Equal(1, m_Tracker.TrackedCount);
    }
}
