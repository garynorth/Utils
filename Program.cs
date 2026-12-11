using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Utils;

const string ServiceName = "SampleManagerZombieReaper";

HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

// When run as a service the working directory is System32; load config from the exe folder.
builder.Configuration.SetBasePath(AppContext.BaseDirectory);

builder.Services.AddWindowsService(options => options.ServiceName = ServiceName);
builder.Logging.AddEventLog(settings => settings.SourceName = ServiceName);

// Daily text log (logs\reaper-YYYYMMDD.log next to the exe), alongside the event log.
var fileLogOptions = new FileLoggerOptions();
builder.Configuration.GetSection(FileLoggerOptions.SectionName).Bind(fileLogOptions);
using var fileLogger = new FileLoggerProvider(fileLogOptions);
builder.Logging.AddProvider(fileLogger);

builder.Services
    .AddOptions<ReaperOptions>()
    .Bind(builder.Configuration.GetSection(ReaperOptions.SectionName))
    .Validate(o => o.Validate().Count == 0, "Invalid Reaper configuration")
    .ValidateOnStart();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ProcessSampler>();
builder.Services.AddSingleton<SmpUsersClient>();
builder.Services.AddHostedService<ReaperWorker>();

// Surface the specific validation errors before the host starts.
var configured = new ReaperOptions();
builder.Configuration.GetSection(ReaperOptions.SectionName).Bind(configured);
IReadOnlyList<string> errors = configured.Validate();
if (errors.Count > 0)
{
    string message = "Configuration errors:" + Environment.NewLine + string.Join(Environment.NewLine, errors);
    Console.Error.WriteLine(message);
    fileLogger.CreateLogger("Startup").LogError("{Message}", message);
    try
    {
        if (OperatingSystem.IsWindows())
            System.Diagnostics.EventLog.WriteEntry(ServiceName, message, System.Diagnostics.EventLogEntryType.Error);
    }
    catch
    {
        // Event source may not exist yet; the console message is enough.
    }
    return 1;
}

builder.Build().Run();
return 0;
