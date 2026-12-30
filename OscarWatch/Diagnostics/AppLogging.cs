using System.Diagnostics;
using Avalonia.Threading;
using OscarWatch.Core.Services;
using Serilog;
using Serilog.Events;

namespace OscarWatch.Diagnostics;

/// <summary>Serilog file logging under %AppData%/OscarWatch/logs.</summary>
public static class AppLogging
{
    private static readonly string DefaultLogDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "OscarWatch",
        "logs");

    private static string? _logDirectoryOverride;
    private static Serilog.Sinks.File.IFlushableFileSink? _flushableFileSink;

    public static string LogDirectory => _logDirectoryOverride ?? DefaultLogDirectory;

    public static void Configure() => ConfigureCore(LogDirectory);

    public static void RegisterGlobalHandlers()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            OnAppDomainUnhandledException(e.ExceptionObject, e.IsTerminating);

        TaskScheduler.UnobservedTaskException += (_, e) =>
            OnUnobservedTaskException(e);

        SettingsService.SaveFailed += ex =>
            Log.Warning(ex, "Settings save failed");
    }

    public static void RegisterAvaloniaHandlers()
    {
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Log.Fatal(e.Exception, "Unhandled UI thread exception");
            FlushFatal();
        };
    }

    /// <summary>Flush pending file log events without closing the global logger.</summary>
    public static void FlushToDisk()
    {
        try
        {
            _flushableFileSink?.FlushToDisk();
        }
        catch
        {
            // Best effort; logging must not throw from global handlers.
        }
    }

    public static void FlushFatal()
    {
        FlushToDisk();
        CloseLogger();
    }

    public static void Shutdown()
    {
        Log.Information("OscarWatch shutting down");
        CloseLogger();
    }

    public static void OpenLogDirectory()
    {
        Directory.CreateDirectory(LogDirectory);
        Process.Start(new ProcessStartInfo
        {
            FileName = LogDirectory,
            UseShellExecute = true
        });
    }

    internal static void ConfigureForTests(string logDirectory)
    {
        ResetForTests();
        _logDirectoryOverride = logDirectory;
        Directory.CreateDirectory(logDirectory);
        ConfigureCore(logDirectory);
    }

    internal static void ResetForTests()
    {
        CloseLogger();
        _logDirectoryOverride = null;
        _flushableFileSink = null;
    }

    internal static void OnUnobservedTaskExceptionForTests(AggregateException exception) =>
        OnUnobservedTaskException(new UnobservedTaskExceptionEventArgs(exception));

    private static void OnUnobservedTaskException(UnobservedTaskExceptionEventArgs e)
    {
        Log.Error(e.Exception, "Unobserved task exception");
        e.SetObserved();
        FlushToDisk();
    }

    private static void OnAppDomainUnhandledException(object exceptionObject, bool isTerminating)
    {
        if (exceptionObject is Exception ex)
            Log.Fatal(ex, "Unhandled AppDomain exception (terminating={IsTerminating})", isTerminating);
        else
            Log.Fatal("Unhandled AppDomain exception: {ExceptionObject}", exceptionObject);

        if (isTerminating)
            FlushFatal();
        else
            FlushToDisk();
    }

    private static void ConfigureCore(string logDirectory)
    {
        Directory.CreateDirectory(logDirectory);

        var logPath = Path.Combine(logDirectory, "oscarwatch-.log");
#if DEBUG
        var minimumLevel = LogEventLevel.Debug;
#else
        var minimumLevel = LogEventLevel.Information;
#endif

        var config = new LoggerConfiguration()
            .MinimumLevel.Is(minimumLevel)
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .Enrich.WithProperty("Application", "OscarWatch")
            .WriteTo.File(
                logPath,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                shared: true,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext} {Message:lj}{NewLine}{Exception}");

#if DEBUG
        config = config.WriteTo.Trace(LogEventLevel.Debug);
#endif

        var logger = config.CreateLogger();
        Log.Logger = logger;
        _flushableFileSink = SerilogFileSinkFlush.TryGetFlushableSink(logger);

        Log.Information("OscarWatch logging started. Log directory: {LogDirectory}", logDirectory);
    }

    private static void CloseLogger()
    {
        try
        {
            Log.CloseAndFlush();
        }
        catch
        {
            // Ignore dispose errors during shutdown.
        }

        _flushableFileSink = null;
    }
}