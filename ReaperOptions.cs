namespace Utils;

/// <summary>
/// Settings bound from the "Reaper" section of appsettings.json. Top-level values are defaults;
/// each entry in <see cref="Instances"/> may override EnableKill, IdleInterval and the thresholds.
/// </summary>
public sealed class ReaperOptions
{
    public const string SectionName = "Reaper";
    public const string SmpExeName = "smp.exe";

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

    /// <summary>Maximum time to wait for smp -users.</summary>
    public TimeSpan SmpTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>When false, the service only logs what it would kill.</summary>
    public bool EnableKill { get; set; } = true;

    /// <summary>The SampleManager instances on this server that the reaper manages.</summary>
    public List<InstanceOptions> Instances { get; set; } = new();

    /// <summary>Returns a list of configuration problems; empty when valid.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(ProcessName))
            errors.Add("Reaper:ProcessName is required.");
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

        if (Instances.Count == 0)
            errors.Add("Reaper:Instances must list at least one instance (Name and ExeFolder). " +
                       "The old single-instance settings InstanceName/SmpExePath are no longer used.");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < Instances.Count; i++)
        {
            InstanceOptions instance = Instances[i];
            string label = string.IsNullOrWhiteSpace(instance.Name) ? $"Reaper:Instances:{i}" : $"Instance '{instance.Name}'";

            if (string.IsNullOrWhiteSpace(instance.Name))
                errors.Add($"Reaper:Instances:{i}:Name is required.");
            else if (!names.Add(instance.Name.Trim()))
                errors.Add($"{label} is listed more than once.");

            if (string.IsNullOrWhiteSpace(instance.ExeFolder))
            {
                errors.Add($"{label}: ExeFolder is required.");
            }
            else if (!Path.IsPathFullyQualified(instance.ExeFolder))
            {
                errors.Add($"{label}: ExeFolder '{instance.ExeFolder}' must be a full path.");
            }
            else
            {
                string folder = InstanceResolver.NormalizeFolder(instance.ExeFolder);
                if (folders.TryGetValue(folder, out string? other))
                    errors.Add($"{label}: ExeFolder '{instance.ExeFolder}' is also used by instance '{other}'. Instances must not share a folder.");
                else
                    folders[folder] = instance.Name ?? string.Empty;

                if (!Directory.Exists(folder))
                    errors.Add($"{label}: ExeFolder '{instance.ExeFolder}' does not exist.");
                else if (!File.Exists(Path.Combine(folder, SmpExeName)))
                    errors.Add($"{label}: {SmpExeName} not found in '{instance.ExeFolder}'.");
            }

            TimeSpan idle = instance.IdleInterval ?? IdleInterval;
            if (idle <= TimeSpan.Zero)
                errors.Add($"{label}: IdleInterval must be positive.");
            else if (idle < ScanInterval)
                errors.Add($"{label}: IdleInterval must be at least Reaper:ScanInterval.");
            if (instance.CpuThresholdMs < 0 || instance.IoThresholdBytes < 0)
                errors.Add($"{label}: thresholds must not be negative.");
        }

        return errors;
    }

    /// <summary>Applies the top-level defaults to each instance. Call only after <see cref="Validate"/> succeeds.</summary>
    public List<InstanceSettings> ResolveInstances() =>
        Instances.Select(i =>
        {
            string folder = InstanceResolver.NormalizeFolder(i.ExeFolder);
            return new InstanceSettings(
                i.Name.Trim(),
                folder,
                Path.Combine(folder, SmpExeName),
                i.IdleInterval ?? IdleInterval,
                i.CpuThresholdMs ?? CpuThresholdMs,
                i.IoThresholdBytes ?? IoThresholdBytes,
                i.EnableKill ?? EnableKill);
        }).ToList();
}

/// <summary>One entry of Reaper:Instances. Null overrides fall back to the top-level value.</summary>
public sealed class InstanceOptions
{
    /// <summary>SampleManager instance name passed to smp -users -instance.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Folder holding this instance's SampleManagerServerHost.exe and smp.exe.</summary>
    public string ExeFolder { get; set; } = string.Empty;

    public bool? EnableKill { get; set; }
    public TimeSpan? IdleInterval { get; set; }
    public double? CpuThresholdMs { get; set; }
    public long? IoThresholdBytes { get; set; }
}

/// <summary>Effective settings for one instance after defaults are applied.</summary>
public sealed record InstanceSettings(
    string Name,
    string ExeFolder,
    string SmpExePath,
    TimeSpan IdleInterval,
    double CpuThresholdMs,
    long IoThresholdBytes,
    bool EnableKill);
