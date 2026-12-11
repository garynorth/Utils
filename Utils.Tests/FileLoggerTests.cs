using Microsoft.Extensions.Logging;

namespace Utils.Tests;

public sealed class FileLoggerTests : IDisposable
{
    private readonly string m_Dir = Path.Combine(Path.GetTempPath(), "ReaperFileLoggerTests", Guid.NewGuid().ToString("N"));
    private DateTime m_Now = new(2026, 12, 10, 23, 59, 0);

    private FileLoggerProvider CreateProvider(int retainDays = 30) =>
        new(new FileLoggerOptions { Directory = m_Dir, RetainDays = retainDays }, () => m_Now);

    private string ReadLog(string date)
    {
        string path = Path.Combine(m_Dir, $"reaper-{date}.log");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return new StreamReader(stream).ReadToEnd();
    }

    [Fact]
    public void WritesTimestampLevelCategoryAndMessage()
    {
        using var provider = CreateProvider();
        provider.CreateLogger("Utils.ReaperWorker").LogWarning("Action=Killed PID={Pid}", 42);

        Assert.Equal("2026-12-10 23:59:00.000 WARN  Utils.ReaperWorker: Action=Killed PID=42" + Environment.NewLine,
            ReadLog("20261210"));
    }

    [Fact]
    public void RollsToNewFileWhenDateChanges()
    {
        using var provider = CreateProvider();
        ILogger logger = provider.CreateLogger("Test");

        logger.LogInformation("before midnight");
        m_Now = m_Now.AddMinutes(2);
        logger.LogInformation("after midnight");

        Assert.Contains("before midnight", ReadLog("20261210"));
        Assert.DoesNotContain("after midnight", ReadLog("20261210"));
        Assert.Contains("after midnight", ReadLog("20261211"));
    }

    [Fact]
    public void AppendsToExistingFileAfterRestart()
    {
        using (var first = CreateProvider())
            first.CreateLogger("Test").LogInformation("first run");
        using (var second = CreateProvider())
            second.CreateLogger("Test").LogInformation("second run");

        string log = ReadLog("20261210");
        Assert.Contains("first run", log);
        Assert.Contains("second run", log);
    }

    [Fact]
    public void IncludesExceptionDetails()
    {
        using var provider = CreateProvider();
        provider.CreateLogger("Test").LogError(new InvalidOperationException("boom"), "Scan failed");

        string log = ReadLog("20261210");
        Assert.Contains("ERROR Test: Scan failed", log);
        Assert.Contains("System.InvalidOperationException: boom", log);
    }

    [Fact]
    public void DeletesFilesOlderThanRetention()
    {
        Directory.CreateDirectory(m_Dir);
        string old = Path.Combine(m_Dir, "reaper-20261101.log");      // 39 days old
        string kept = Path.Combine(m_Dir, "reaper-20261201.log");     // 9 days old
        string unrelated = Path.Combine(m_Dir, "something-else.log");
        File.WriteAllText(old, "x");
        File.WriteAllText(kept, "x");
        File.WriteAllText(unrelated, "x");

        using var provider = CreateProvider(retainDays: 30);
        provider.CreateLogger("Test").LogInformation("hello");

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(kept));
        Assert.True(File.Exists(unrelated));
    }

    [Fact]
    public void RetainDaysZeroKeepsEverything()
    {
        Directory.CreateDirectory(m_Dir);
        string old = Path.Combine(m_Dir, "reaper-20200101.log");
        File.WriteAllText(old, "x");

        using var provider = CreateProvider(retainDays: 0);
        provider.CreateLogger("Test").LogInformation("hello");

        Assert.True(File.Exists(old));
    }

    [Fact]
    public void RelativeDirectoryResolvesAgainstExeFolder()
    {
        using var provider = new FileLoggerProvider(new FileLoggerOptions { Directory = "logs" });
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "logs"), provider.LogDirectory);
    }

    public void Dispose()
    {
        try { Directory.Delete(m_Dir, recursive: true); } catch { }
    }
}
