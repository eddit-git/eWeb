using eWeb.Core;
using Serilog;
using Serilog.Core;
using Serilog.Formatting.Json;

namespace eWeb.Diagnostics;

public static class LogConfiguration
{
    /// <summary>Structured JSON logs, rolled daily and capped at 14 files of 10 MB.</summary>
    public static Logger Create(AppPaths paths) => new LoggerConfiguration()
        .MinimumLevel.Information()
        .WriteTo.File(new JsonFormatter(), Path.Combine(paths.Logs, "eweb-.json"),
            rollingInterval: RollingInterval.Day, fileSizeLimitBytes: 10 * 1024 * 1024,
            rollOnFileSizeLimit: true, retainedFileCountLimit: 14, shared: true)
        .CreateLogger();
}
