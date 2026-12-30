using OscarWatch.Diagnostics;
using Serilog;

namespace OscarWatch.Tests;

public sealed class AppLoggingTests : IDisposable
{
    private readonly string _logDirectory = Path.Combine(
        Path.GetTempPath(),
        "OscarWatch.Tests",
        $"app-logging-{Guid.NewGuid():N}");

    public void Dispose() => AppLogging.ResetForTests();

    [Fact]
    public void Unobserved_task_exception_handler_keeps_file_logging_active()
    {
        AppLogging.ConfigureForTests(_logDirectory);

        const string before = "marker-before-unobserved";
        const string after = "marker-after-unobserved";
        Log.Information(before);

        var aggregate = new AggregateException(new InvalidOperationException("synthetic unobserved failure"));
        AppLogging.OnUnobservedTaskExceptionForTests(aggregate);

        Log.Information(after);

        var logText = ReadLatestLogText();
        Assert.Contains(before, logText);
        Assert.Contains("Unobserved task exception", logText);
        Assert.Contains("synthetic unobserved failure", logText);
        Assert.Contains(after, logText);
    }

    [Fact]
    public void Flush_fatal_writes_buffered_events_before_closing_logger()
    {
        AppLogging.ConfigureForTests(_logDirectory);

        const string marker = "marker-before-fatal-flush";
        Log.Fatal("Synthetic fatal for flush test: {Marker}", marker);

        AppLogging.FlushFatal();

        var logText = ReadLatestLogText();
        Assert.Contains(marker, logText);
        Assert.Contains("Synthetic fatal for flush test", logText);
    }

    private string ReadLatestLogText()
    {
        var logFile = Directory.GetFiles(_logDirectory, "oscarwatch-*.log").Single();
        return File.ReadAllText(logFile);
    }
}