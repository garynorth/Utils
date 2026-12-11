namespace Utils.Tests;

public class InstanceResolverTests
{
    private static InstanceSettings Instance(string name, string folder) =>
        new(name, folder, Path.Combine(folder, "smp.exe"), TimeSpan.FromMinutes(30), 500, 65536, EnableKill: false);

    private readonly InstanceResolver m_Resolver = new(
    [
        Instance("QUIDEL", @"C:\Thermo\SampleManager\Server\QUIDEL\Exe"),
        Instance("AMGEN", @"C:\Thermo\SampleManager\Server\AMGEN\Exe\"),
    ]);

    [Fact]
    public void ProcessInInstanceFolder_ResolvesToThatInstance()
    {
        Assert.Equal("QUIDEL", m_Resolver.Resolve(@"C:\Thermo\SampleManager\Server\QUIDEL\Exe\SampleManagerServerHost.exe")?.Name);
        Assert.Equal("AMGEN", m_Resolver.Resolve(@"C:\Thermo\SampleManager\Server\AMGEN\Exe\SampleManagerServerHost.exe")?.Name);
    }

    [Fact]
    public void MatchIsCaseInsensitiveAndIgnoresTrailingSeparator()
    {
        Assert.Equal("QUIDEL", m_Resolver.Resolve(@"c:\thermo\samplemanager\server\quidel\exe\SAMPLEMANAGERSERVERHOST.EXE")?.Name);
        Assert.Equal("AMGEN", m_Resolver.Resolve(@"C:\Thermo\SampleManager\Server\AMGEN\Exe\SampleManagerServerHost.exe")?.Name);
    }

    [Fact]
    public void OtherInstanceFolder_IsNotMatched()
    {
        // The core safety property: CHEVRON_EU is not configured, so its hosts must never be candidates.
        Assert.Null(m_Resolver.Resolve(@"C:\Thermo\SampleManager\Server\CHEVRON_EU\Exe\SampleManagerServerHost.exe"));
    }

    [Theory]
    [InlineData(@"C:\Thermo\SampleManager\Server\QUIDEL\Exe\Sub\SampleManagerServerHost.exe")] // subfolder
    [InlineData(@"C:\Thermo\SampleManager\Server\QUIDEL\SampleManagerServerHost.exe")]         // parent folder
    [InlineData(@"C:\Thermo\SampleManager\Server\QUIDEL\Exe2\SampleManagerServerHost.exe")]    // prefix lookalike
    [InlineData(@"C:\Thermo\SampleManager\Server\QUIDEL\Exe\..\..\AMGEN2\Exe\SampleManagerServerHost.exe")]
    public void OnlyExactFolderMatches(string path)
    {
        Assert.Null(m_Resolver.Resolve(path));
    }

    [Fact]
    public void DotSegmentsAreNormalized()
    {
        Assert.Equal("AMGEN", m_Resolver.Resolve(@"C:\Thermo\SampleManager\Server\QUIDEL\..\AMGEN\Exe\SampleManagerServerHost.exe")?.Name);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("SampleManagerServerHost.exe")]
    [InlineData(@"Exe\SampleManagerServerHost.exe")]
    public void UnknownOrRelativePath_IsNotMatched(string? path)
    {
        Assert.Null(m_Resolver.Resolve(path));
    }
}
