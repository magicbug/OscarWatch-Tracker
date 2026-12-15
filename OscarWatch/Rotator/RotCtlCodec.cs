using System.Globalization;

namespace OscarWatch.Rotator;

/// <summary>
/// Wire codec for the Hamlib <c>rotctld</c> TCP text protocol (and compatible network adaptors
/// such as the G-5500 Hamlib Adaptor).
/// </summary>
public static class RotCtlCodec
{
    public const string GetPositionCommand = "p\n";
    public const string StopCommand = "S\n";
    public const string QuitCommand = "q\n";

    public static string BuildSetPositionCommand(double azimuthDeg, double elevationDeg) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"P {azimuthDeg:F2} {elevationDeg:F2}\n");

    /// <summary>
    /// Returns true once <paramref name="buffer"/> contains a complete newline-terminated
    /// <c>RPRT &lt;code&gt;</c> reply line.
    /// </summary>
    public static bool HasCompleteReportReply(string buffer)
    {
        if (string.IsNullOrEmpty(buffer))
            return false;

        foreach (var line in EnumerateCompleteLines(buffer))
        {
            if (line.StartsWith("RPRT ", StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Returns true once <paramref name="buffer"/> contains a complete <c>p</c> / <c>\get_pos</c> reply:
    /// either two plain numeric lines (<c>az\nel\n</c>), or a terminating <c>RPRT &lt;code&gt;</c> line
    /// (which covers both error replies and extended labeled replies such as
    /// <c>Azimuth: ...\nElevation: ...\nRPRT 0\n</c>).
    /// </summary>
    public static bool HasCompletePositionReply(string buffer)
    {
        if (string.IsNullOrEmpty(buffer))
            return false;

        var hasLabeledLine = false;
        var plainLines = 0;
        foreach (var line in EnumerateCompleteLines(buffer))
        {
            if (line.StartsWith("RPRT ", StringComparison.Ordinal))
                return true;

            if (line.Contains(':'))
            {
                hasLabeledLine = true;
                continue;
            }

            plainLines++;
            if (!hasLabeledLine && plainLines >= 2)
                return true;
        }

        return false;
    }

    /// <summary>Parses a <c>RPRT &lt;code&gt;</c> status line from a <c>rotctld</c> response.</summary>
    public static bool TryParseReportCode(string response, out int code)
    {
        code = 0;
        if (string.IsNullOrEmpty(response))
            return false;

        foreach (var line in EnumerateAllLines(response))
        {
            if (!line.StartsWith("RPRT ", StringComparison.Ordinal))
                continue;

            var valueSpan = line.AsSpan(5).Trim();
            if (int.TryParse(valueSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out code))
                return true;
        }

        return false;
    }

    /// <summary>Returns true when the response contains <c>RPRT 0</c>.</summary>
    public static bool IsReportSuccess(string response) =>
        TryParseReportCode(response, out var code) && code == 0;

    /// <summary>
    /// Parses a <c>p</c> / <c>\get_pos</c> response into azimuth and elevation degrees.
    /// Supports both standard two-line numeric replies (<c>180.00\n45.00\n</c>, with or without
    /// trailing NUL padding) and labeled replies (<c>Azimuth: 180.00\nElevation: 45.00\n</c>).
    /// </summary>
    public static bool TryParsePosition(string response, out double azimuthDeg, out double elevationDeg)
    {
        azimuthDeg = 0;
        elevationDeg = 0;
        if (string.IsNullOrEmpty(response))
            return false;

        double? labeledAz = null;
        double? labeledEl = null;
        double? firstNumber = null;
        double? secondNumber = null;

        foreach (var line in EnumerateAllLines(response))
        {
            if (line.StartsWith("RPRT ", StringComparison.Ordinal))
            {
                if (int.TryParse(line.AsSpan(5).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code)
                    && code != 0)
                    return false;
                continue;
            }

            if (TryParseLabeledValue(line, "Azimuth:", out var azVal))
            {
                labeledAz = azVal;
                continue;
            }

            if (TryParseLabeledValue(line, "Elevation:", out var elVal))
            {
                labeledEl = elVal;
                continue;
            }

            if (TryParseFiniteDouble(line.AsSpan(), out var numeric))
            {
                if (firstNumber is null)
                    firstNumber = numeric;
                else if (secondNumber is null)
                    secondNumber = numeric;
            }
        }

        if (labeledAz is { } az && labeledEl is { } el)
        {
            azimuthDeg = az;
            elevationDeg = el;
            return true;
        }

        if (firstNumber is { } rawAz && secondNumber is { } rawEl)
        {
            azimuthDeg = rawAz;
            elevationDeg = rawEl;
            return true;
        }

        return false;
    }

    private static bool TryParseLabeledValue(string line, string prefix, out double value)
    {
        value = 0;
        if (!line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;

        return TryParseFiniteDouble(line.AsSpan(prefix.Length).Trim(), out value);
    }

    private static bool TryParseFiniteDouble(ReadOnlySpan<char> span, out double value) =>
        double.TryParse(span, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
        && double.IsFinite(value);

    private static IEnumerable<string> EnumerateCompleteLines(string buffer)
    {
        var start = 0;
        while (start < buffer.Length)
        {
            var newlineIndex = buffer.IndexOf('\n', start);
            if (newlineIndex < 0)
                yield break;

            var cleaned = CleanLine(buffer.AsSpan(start, newlineIndex - start));
            if (cleaned.Length > 0)
                yield return cleaned;

            start = newlineIndex + 1;
        }
    }

    private static IEnumerable<string> EnumerateAllLines(string response)
    {
        var start = 0;
        while (start < response.Length)
        {
            var end = response.IndexOfAny(['\r', '\n'], start);
            if (end < 0)
                end = response.Length;

            var cleaned = CleanLine(response.AsSpan(start, end - start));
            if (cleaned.Length > 0)
                yield return cleaned;

            if (end < response.Length && response[end] == '\r' && end + 1 < response.Length && response[end + 1] == '\n')
                start = end + 2;
            else
                start = end + 1;
        }
    }

    private static string CleanLine(ReadOnlySpan<char> span)
    {
        // Strip NUL bytes (some embedded rotctld implementations send fixed-size zero-padded buffers)
        // along with surrounding CR/whitespace.
        var trimmed = span.Trim("\0\r\t ".AsSpan());
        if (trimmed.IsEmpty)
            return string.Empty;

        if (!trimmed.Contains('\0'))
            return trimmed.ToString();

        var chars = new char[trimmed.Length];
        var count = 0;
        for (var i = 0; i < trimmed.Length; i++)
        {
            if (trimmed[i] != '\0')
                chars[count++] = trimmed[i];
        }

        return new string(chars, 0, count).Trim();
    }
}
