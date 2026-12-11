using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace Utils;

/// <summary>
/// Runs "smp -users -instance &lt;instance&gt;" and returns the PIDs of active
/// foreground SampleManager sessions. Ported from OrphanProcessCleanupTask.
/// </summary>
public sealed partial class SmpUsersClient
{
    private const int IdColumnStart = 71;
    private const int IdColumnWidth = 8;

    private readonly ReaperOptions m_Options;

    public SmpUsersClient(IOptions<ReaperOptions> options)
    {
        m_Options = options.Value;
    }

    /// <summary>
    /// Returns the foreground session PIDs of one instance, using that instance's own smp.exe.
    /// Throws if smp fails or times out; callers must then kill nothing for that instance.
    /// </summary>
    public async Task<HashSet<int>> GetActivePidsAsync(InstanceSettings instance, CancellationToken cancellationToken)
    {
        string arguments = "-users -instance " + QuoteArgument(instance.Name);
        CommandResult result = await RunProcessAsync(instance.SmpExePath, arguments, m_Options.SmpTimeout, cancellationToken);

        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"smp -users -instance {instance.Name} failed. ExitCode={result.ExitCode}. {result.StdErr.Trim()}");
        }

        return ParseActivePids(result.StdOut, ProcessExists);
    }

    /// <summary>
    /// Extracts PIDs from the "Foreground" lines of smp -users output.
    /// <paramref name="pidExists"/> is used only by the fallback regex to pick
    /// the number on the line that is a live PID.
    /// </summary>
    public static HashSet<int> ParseActivePids(string output, Func<int, bool> pidExists)
    {
        var pids = new HashSet<int>();

        foreach (string line in SplitLines(output))
        {
            if (line.IndexOf("Foreground", StringComparison.OrdinalIgnoreCase) < 0)
                continue;

            int pid = ExtractPidFromLine(line, pidExists);
            if (pid > 0)
                pids.Add(pid);
        }

        return pids;
    }

    public static int ExtractPidFromLine(string line, Func<int, bool> pidExists)
    {
        // Fixed-width ID column (chars 71-78). Real smp -users lines are 79 chars
        // with no trailing padding, so do not require the full column width.
        if (line.Length > IdColumnStart)
        {
            string columnPid = line.Substring(IdColumnStart, Math.Min(IdColumnWidth, line.Length - IdColumnStart)).Trim();
            if (int.TryParse(columnPid, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed > 0)
                return parsed;
        }

        // Fallback for other layouts. ID is the last column, so scan from the right
        // to avoid mistaking the leading Count column for a PID.
        foreach (Match match in NumberRegex().Matches(line).Reverse())
        {
            if (int.TryParse(match.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) &&
                parsed > 0 &&
                pidExists(parsed))
            {
                return parsed;
            }
        }

        return 0;
    }

    private static async Task<CommandResult> RunProcessAsync(
        string fileName, string arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(fileName) ?? string.Empty
            }
        };

        if (!process.Start())
            throw new InvalidOperationException("Unable to start process: " + fileName);

        // Read both streams concurrently so a full stderr pipe cannot block stdout.
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException($"Process timed out: {fileName} {arguments}");
        }

        return new CommandResult(process.ExitCode, await stdoutTask, await stderrTask);
    }

    private static bool ProcessExists(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private static string QuoteArgument(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";

    private static string[] SplitLines(string text) =>
        (text ?? string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

    [GeneratedRegex(@"\b\d{2,8}\b")]
    private static partial Regex NumberRegex();

    private sealed record CommandResult(int ExitCode, string StdOut, string StdErr);
}
