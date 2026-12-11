using System.Text;
using Microsoft.Extensions.Logging;

namespace Utils;

/// <summary>
/// Settings bound from the "Logging:File" section of appsettings.json.
/// </summary>
public sealed class FileLoggerOptions
{
    public const string SectionName = "Logging:File";

    /// <summary>Log folder; a relative path is resolved against the exe folder.</summary>
    public string Directory { get; set; } = "logs";

    /// <summary>Daily files older than this many days are deleted. 0 keeps everything.</summary>
    public int RetainDays { get; set; } = 30;
}

/// <summary>
/// Writes one plain-text file per day (reaper-YYYYMMDD.log). Thread-safe; logging failures are
/// swallowed so a full disk or locked file can never stop the service.
/// </summary>
[ProviderAlias("File")]
public sealed class FileLoggerProvider : ILoggerProvider
{
    private readonly object m_Lock = new();
    private readonly string m_Directory;
    private readonly int m_RetainDays;
    private readonly Func<DateTime> m_Now;
    private DateTime m_CurrentDate;
    private StreamWriter? m_Writer;
    private bool m_ReportedFailure;

    public FileLoggerProvider(FileLoggerOptions options, Func<DateTime>? now = null)
    {
        m_Directory = Path.GetFullPath(options.Directory, AppContext.BaseDirectory);
        m_RetainDays = options.RetainDays;
        m_Now = now ?? (() => DateTime.Now);
    }

    public string LogDirectory => m_Directory;

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    internal void Write(LogLevel level, string category, string message, Exception? exception)
    {
        DateTime now = m_Now();
        var line = new StringBuilder()
            .Append(now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
            .Append(' ').Append(LevelText(level))
            .Append(' ').Append(category)
            .Append(": ").Append(message);
        if (exception != null)
            line.AppendLine().Append(exception);

        lock (m_Lock)
        {
            try
            {
                if (m_Writer == null || now.Date != m_CurrentDate)
                    OpenFile(now.Date);
                m_Writer!.WriteLine(line.ToString());
            }
            catch (Exception ex)
            {
                CloseWriter();
                if (!m_ReportedFailure)
                {
                    m_ReportedFailure = true;
                    try { Console.Error.WriteLine($"File logging to {m_Directory} failed: {ex.Message}"); } catch { }
                }
            }
        }
    }

    private void OpenFile(DateTime date)
    {
        CloseWriter();
        System.IO.Directory.CreateDirectory(m_Directory);
        string path = Path.Combine(m_Directory, $"reaper-{date:yyyyMMdd}.log");
        // ReadWrite sharing lets people open the file in Notepad while the service is running.
        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        m_Writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
        m_CurrentDate = date;
        DeleteOldFiles(date);
    }

    private void DeleteOldFiles(DateTime today)
    {
        if (m_RetainDays <= 0)
            return;
        DateTime cutoff = today.AddDays(-m_RetainDays);
        foreach (string file in System.IO.Directory.EnumerateFiles(m_Directory, "reaper-*.log"))
        {
            string stamp = Path.GetFileNameWithoutExtension(file).Substring("reaper-".Length);
            if (DateTime.TryParseExact(stamp, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out DateTime fileDate)
                && fileDate < cutoff)
            {
                try { File.Delete(file); } catch { /* in use or no permission; try again tomorrow */ }
            }
        }
    }

    private void CloseWriter()
    {
        try { m_Writer?.Dispose(); } catch { }
        m_Writer = null;
    }

    private static string LevelText(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRACE",
        LogLevel.Debug => "DEBUG",
        LogLevel.Information => "INFO ",
        LogLevel.Warning => "WARN ",
        LogLevel.Error => "ERROR",
        LogLevel.Critical => "CRIT ",
        _ => "NONE ",
    };

    public void Dispose()
    {
        lock (m_Lock)
            CloseWriter();
    }

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
                return;
            provider.Write(logLevel, category, formatter(state, exception), exception);
        }
    }
}
