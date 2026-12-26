using System.Net;
using System.Net.Http;
using System.IO;
using System.Reflection;
using System.Windows;
using eWeb.Core;
using eWeb.Privacy;
using eWeb.Diagnostics;
using eWeb.Network;
using eWeb.Profiles;
using eWeb.UI.Controls;
using eWeb.UI.Shell;
using eWeb.Updater;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace eWeb.App;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        Serilog.Core.Logger logger;
        AppPaths paths;
        SingleInstance? instance;
        // What Windows passes on comes from other programs, so nothing after this word can be an option.
        string? address;
        if (Array.IndexOf(args, OpenArgument) is >= 0 and var open) (address, args) = (args.ElementAtOrDefault(open + 1), args[..open]);
        else address = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal) && AddressParser.Parse(a) is not null);
        try
        {
            paths = AppPaths.FromArguments(args, AppContext.BaseDirectory);
            instance = SingleInstance.TryClaim(paths);
            if (instance is null)
            {
                SingleInstance.Forward(paths, address);
                return 0;
            }
            logger = LogConfiguration.Create(paths);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "eWeb could not start", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }

        var (isRestarting, isSafeRestart, result) = (false, false, 0);
        using (instance)
        using (logger)
        {
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                logger.Fatal(e.ExceptionObject as Exception, "Unhandled exception");
                logger.Dispose();
            };
            TaskScheduler.UnobservedTaskException += (_, e) => logger.Error(e.Exception, "Unobserved task exception");

            using var host = BuildHost(paths, logger, isSafeMode: args.Contains(SafeModeArgument));
            var restores = args.Contains(RestoreArgument);
            logger.Information("eWeb {Version} starting", typeof(Program).Assembly.GetName().Version);
            var app = new App(host.Services, instance, logger, address, restores);
            var exitCode = app.Run();
            (isRestarting, isSafeRestart) = (app.IsRestarting, app.IsSafeRestart);
            logger.Information("eWeb exited with code {ExitCode}", exitCode);
            result = exitCode;
            if (isRestarting && !isSafeRestart)
                try { if (host.Services.GetRequiredService<UpdateService>().InstallReady((program, arguments) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(program, arguments) { UseShellExecute = false })?.Dispose())) isRestarting = false; }
                catch (Exception ex) when (ex is UpdateException or IOException or System.ComponentModel.Win32Exception) { logger.Error(ex, "The update could not be installed"); }
        }
        // Only now is the data folder free for the next one.
        if (isRestarting && Environment.ProcessPath is { } program)
        {
            var start = new System.Diagnostics.ProcessStartInfo(program) { UseShellExecute = false };
            for (var i = 0; i < args.Length; i++)
                if (args[i] == "--data-dir" && i + 1 < args.Length) { start.ArgumentList.Add(args[i]); start.ArgumentList.Add(args[++i]); }
            start.ArgumentList.Add(RestoreArgument);
            if (isSafeRestart) start.ArgumentList.Add(SafeModeArgument);
            using var next = System.Diagnostics.Process.Start(start);
        }
        return result;
    }

    private const string RestoreArgument = "--restore", SafeModeArgument = "--safe-mode", OpenArgument = "--open";

    /// <summary>Who makes a build that updates itself says where from, with the properties UpdateFeed and UpdateKey.</summary>
    private static UpdateSource DescribeUpdates()
    {
        var facts = typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().ToDictionary(a => a.Key, a => a.Value ?? "");
        // The installer puts its remover beside the program.
        return new UpdateSource(Uri.TryCreate(facts.GetValueOrDefault("UpdateFeed"), UriKind.Absolute, out var feed) && feed.Scheme == Uri.UriSchemeHttps ? feed : null, facts.GetValueOrDefault("UpdateKey", ""),
            typeof(Program).Assembly.GetName().Version!, File.Exists(Path.Combine(AppContext.BaseDirectory, "Uninstall.exe")));
    }

    /// <summary>The proxy of the profile that was opened first.</summary>
    internal sealed class SharedProxy : IWebProxy
    {
        public IWebProxy? Current { get; set; }
        public ICredentials? Credentials { get => Current?.Credentials; set => throw new NotSupportedException(); }
        public Uri? GetProxy(Uri destination) => (Current ?? HttpClient.DefaultProxy).GetProxy(destination);
        public bool IsBypassed(Uri host) => GetProxy(host) is null;
    }

    /// <param name="network">Answers the requests eWeb makes itself, or null for the real network.</param>
    internal static IHost BuildHost(AppPaths paths, ILogger logger, HttpMessageHandler? network = null, bool isSafeMode = false)
    {
        // Defaults are off so environment variables and stray config files cannot alter the browser.
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Services.AddSerilog(logger);
        builder.Services.AddSingleton(paths);
        builder.Services.AddSingleton(new StartOptions(isSafeMode));
        builder.Services.AddSingleton<IProfileManager, ProfileManager>();
        builder.Services.AddSingleton<IProfileContextFactory, ProfileContextFactory>();
        builder.Services.AddSingleton<IDialogs, Dialogs>();
        builder.Services.AddSingleton<WindowManager>();
        builder.Services.AddSingleton<IDiagnosticsService>(_ => new DiagnosticsService(paths.Logs));
        // Requests eWeb makes itself carry no cookies and no identity.
        builder.Services.AddSingleton<SharedProxy>();
        builder.Services.AddSingleton<Func<IWebProxy, HttpClient>>(_ => proxy => new HttpClient(network ?? new SocketsHttpHandler { Proxy = proxy, UseCookies = false, AutomaticDecompression = DecompressionMethods.All, PooledConnectionLifetime = TimeSpan.FromMinutes(10) }, disposeHandler: network is null)
        {
            Timeout = TimeSpan.FromSeconds(30),
        });
        // Only for filter lists, which all profiles share.
        builder.Services.AddSingleton(s => s.GetRequiredService<Func<IWebProxy, HttpClient>>()(s.GetRequiredService<SharedProxy>()));
        builder.Services.AddSingleton(s =>
        {
            var updates = new UpdateService(DescribeUpdates(), s.GetRequiredService<HttpClient>(), paths.Updates);
            updates.Clean();
            return updates;
        });
        builder.Services.AddSingleton<IUpdateService>(s => s.GetRequiredService<UpdateService>());
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<FilterLibrary>();
        builder.Services.AddSingleton<IUserVerifier, WindowsHello>();
        return builder.Build();
    }
}
