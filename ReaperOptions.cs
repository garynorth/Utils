namespace Utils;

/// <summary>
/// Settings bound from the "Reaper" section of appsettings.json.
/// </summary>
public sealed class ReaperOptions
{
    public const string SectionName = "Reaper";

    /// <summary>Process name without the .exe suffix.</summary>
    public string ProcessName { get; set; } = "SampleManagerServerHost";

    /// <summary>How long a process must show no CPU/I/O activity before it may be killed.</summary>
    public TimeSpan IdleInterval { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>Time between scans.</summary>
    public TimeSpan ScanInterval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>CPU time growth (ms) between two scans that still counts as idle.</summary>
    public double CpuThresholdMs { get; set; } = 500;

    /// <summary>I/O byte growth (read + write + other) between two scans that still counts as idle.</summary>
    public long IoThresholdBytes { get; set; } = 64 * 1024;

    /// <summary>Full path to smp.exe.</summary>
    public string SmpExePath { get; set; } = string.Empty;

    /// <summary>SampleManager instance name passed to smp -users -instance.</summary>
    public string InstanceName { get; set; } = string.Empty;

    /// <summary>Maximum time to wait for smp -users.</summary>
    public TimeSpan SmpTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>When false, the service only logs what it would kill.</summary>
    public bool EnableKill { get; set; } = true;

    /// <summary>Returns a list of configuration problems; empty when valid.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(ProcessName))
            errors.Add("Reaper:ProcessName is required.");
        if (string.IsNullOrWhiteSpace(InstanceName))
            errors.Add("Reaper:InstanceName is required.");
        if (string.IsNullOrWhiteSpace(SmpExePath))
            errors.Add("Reaper:SmpExePath is required.");
        else if (!File.Exists(SmpExePath))
            errors.Add($"Reaper:SmpExePath '{SmpExePath}' does not exist.");
        if (IdleInterval <= TimeSpan.Zero)
            errors.Add("Reaper:IdleInterval must be positive.");
        if (ScanInterval <= TimeSpan.Zero)
            errors.Add("Reaper:ScanInterval must be positive.");
        if (IdleInterval < ScanInterval)
            errors.Add("Reaper:IdleInterval must be at least Reaper:ScanInterval.");
        if (SmpTimeout <= TimeSpan.Zero)
            errors.Add("Reaper:SmpTimeout must be positive.");
        if (CpuThresholdMs < 0 || IoThresholdBytes < 0)
            errors.Add("Reaper thresholds must not be negative.");

        return errors;
    }
}
