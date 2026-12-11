namespace Utils.Tests;

public sealed class ReaperOptionsTests : IDisposable
{
    private readonly string m_Root = Path.Combine(Path.GetTempPath(), "ReaperOptionsTests", Guid.NewGuid().ToString("N"));

    private string MakeExeFolder(string instance, bool withSmp = true)
    {
        string folder = Path.Combine(m_Root, instance, "Exe");
        Directory.CreateDirectory(folder);
        if (withSmp)
            File.WriteAllText(Path.Combine(folder, "smp.exe"), "");
        return folder;
    }

    private static ReaperOptions Options(params InstanceOptions[] instances) => new() { Instances = instances.ToList() };

    [Fact]
    public void ValidMultiInstanceConfig_HasNoErrors()
    {
        ReaperOptions options = Options(
            new InstanceOptions { Name = "QUIDEL", ExeFolder = MakeExeFolder("QUIDEL") },
            new InstanceOptions { Name = "AMGEN", ExeFolder = MakeExeFolder("AMGEN") });

        Assert.Empty(options.Validate());
    }

    [Fact]
    public void NoInstances_IsAnError()
    {
        Assert.Contains(Options().Validate(), e => e.Contains("Reaper:Instances must list at least one instance"));
    }

    [Fact]
    public void SharedFolder_IsAnError()
    {
        string folder = MakeExeFolder("QUIDEL");
        ReaperOptions options = Options(
            new InstanceOptions { Name = "QUIDEL", ExeFolder = folder },
            new InstanceOptions { Name = "OTHER", ExeFolder = folder.ToUpperInvariant() + "\\" });

        Assert.Contains(options.Validate(), e => e.Contains("must not share a folder"));
    }

    [Fact]
    public void DuplicateName_IsAnError()
    {
        ReaperOptions options = Options(
            new InstanceOptions { Name = "QUIDEL", ExeFolder = MakeExeFolder("A") },
            new InstanceOptions { Name = "quidel", ExeFolder = MakeExeFolder("B") });

        Assert.Contains(options.Validate(), e => e.Contains("listed more than once"));
    }

    [Fact]
    public void MissingFolderOrSmp_IsAnError()
    {
        ReaperOptions options = Options(
            new InstanceOptions { Name = "GONE", ExeFolder = Path.Combine(m_Root, "GONE", "Exe") },
            new InstanceOptions { Name = "NOSMP", ExeFolder = MakeExeFolder("NOSMP", withSmp: false) });

        IReadOnlyList<string> errors = options.Validate();
        Assert.Contains(errors, e => e.Contains("'GONE'") && e.Contains("does not exist"));
        Assert.Contains(errors, e => e.Contains("'NOSMP'") && e.Contains("smp.exe not found"));
    }

    [Fact]
    public void RelativeFolderOrMissingName_IsAnError()
    {
        ReaperOptions options = Options(
            new InstanceOptions { Name = "REL", ExeFolder = @"QUIDEL\Exe" },
            new InstanceOptions { Name = "", ExeFolder = MakeExeFolder("X") });

        IReadOnlyList<string> errors = options.Validate();
        Assert.Contains(errors, e => e.Contains("must be a full path"));
        Assert.Contains(errors, e => e.Contains("Reaper:Instances:1:Name is required"));
    }

    [Fact]
    public void InstanceIdleIntervalShorterThanScan_IsAnError()
    {
        ReaperOptions options = Options(
            new InstanceOptions { Name = "QUIDEL", ExeFolder = MakeExeFolder("QUIDEL"), IdleInterval = TimeSpan.FromSeconds(10) });

        Assert.Contains(options.Validate(), e => e.Contains("'QUIDEL'") && e.Contains("at least Reaper:ScanInterval"));
    }

    [Fact]
    public void ResolveInstances_AppliesDefaultsAndOverrides()
    {
        string quidel = MakeExeFolder("QUIDEL");
        string amgen = MakeExeFolder("AMGEN");
        var options = new ReaperOptions
        {
            EnableKill = true,
            IdleInterval = TimeSpan.FromMinutes(30),
            CpuThresholdMs = 500,
            IoThresholdBytes = 1000,
            Instances =
            [
                new InstanceOptions { Name = " QUIDEL ", ExeFolder = quidel + "\\" },
                new InstanceOptions { Name = "AMGEN", ExeFolder = amgen, EnableKill = false,
                    IdleInterval = TimeSpan.FromHours(2), CpuThresholdMs = 50, IoThresholdBytes = 10 },
            ],
        };

        List<InstanceSettings> resolved = options.ResolveInstances();

        Assert.Equal(new InstanceSettings("QUIDEL", quidel, Path.Combine(quidel, "smp.exe"),
            TimeSpan.FromMinutes(30), 500, 1000, true), resolved[0]);
        Assert.Equal(new InstanceSettings("AMGEN", amgen, Path.Combine(amgen, "smp.exe"),
            TimeSpan.FromHours(2), 50, 10, false), resolved[1]);
    }

    public void Dispose()
    {
        try { Directory.Delete(m_Root, recursive: true); } catch { }
    }
}
