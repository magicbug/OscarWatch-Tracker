using System.Collections;
using System.Reflection;
using Serilog;
using Serilog.Core;
using Serilog.Sinks.File;

namespace OscarWatch.Diagnostics;

/// <summary>Locates the rolling file sink so non-fatal handlers can flush without closing Serilog.</summary>
internal static class SerilogFileSinkFlush
{
    internal static IFlushableFileSink? TryGetFlushableSink(ILogger logger)
    {
        if (logger is not Logger coreLogger)
            return null;

        var sinkField = typeof(Logger).GetField("_sink", BindingFlags.Instance | BindingFlags.NonPublic);
        var rootSink = sinkField?.GetValue(coreLogger);
        return FindFlushableSink(rootSink);
    }

    private static IFlushableFileSink? FindFlushableSink(object? sink)
    {
        if (sink is null)
            return null;

        if (sink is IFlushableFileSink flushable)
            return flushable;

        var type = sink.GetType();
        foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            var value = field.GetValue(sink);
            if (value is null)
                continue;

            if (value is IFlushableFileSink nestedFlushable)
                return nestedFlushable;

            if (value is ILogEventSink nestedSink)
            {
                var found = FindFlushableSink(nestedSink);
                if (found is not null)
                    return found;
            }

            if (value is IEnumerable enumerable and not string)
            {
                foreach (var item in enumerable)
                {
                    var found = FindFlushableSink(item);
                    if (found is not null)
                        return found;
                }
            }
        }

        return null;
    }
}