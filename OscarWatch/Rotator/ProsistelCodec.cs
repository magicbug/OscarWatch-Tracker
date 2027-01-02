using System.Globalization;
using OscarWatch.Core.Models;

namespace OscarWatch.Rotator;

/// <summary>
/// PRO.SIS.TEL serial framing: STX + unit id + command + CR, replies
/// STX + unit + ',' + command + ',' + data + CR.
/// </summary>
internal static class ProsistelCodec
{
    public const char Stx = '\x02';
    public const char Cr = '\r';

    public static char AzimuthId(ProsistelProtocol protocol) => 'A';

    public static char ElevationId(ProsistelProtocol protocol) =>
        protocol == ProsistelProtocol.CboxAzEl ? 'E' : 'B';

    public static double AngleMultiplier(ProsistelProtocol protocol) =>
        protocol == ProsistelProtocol.CboxAzEl ? 1.0 : 10.0;

    /// <summary>Soft-stop GOTO angle in protocol units (977 whole degrees, 9777 tenths).</summary>
    public static int SoftStopAngle(ProsistelProtocol protocol) =>
        protocol == ProsistelProtocol.CboxAzEl ? 977 : 9777;

    public static string FormatStopCpm(char unitId) => $"{Stx}{unitId}S{Cr}";

    public static string FormatQuery(char unitId) => $"{Stx}{unitId}?{Cr}";

    public static string FormatGoto(char unitId, double degrees, ProsistelProtocol protocol)
    {
        var scaled = (int)Math.Round(degrees * AngleMultiplier(protocol), MidpointRounding.AwayFromZero);
        if (scaled < 0)
            scaled = 0;
        return FormatGotoRaw(unitId, scaled);
    }

    public static string FormatStop(char unitId, ProsistelProtocol protocol) =>
        FormatGotoRaw(unitId, SoftStopAngle(protocol));

    public static string FormatGotoRaw(char unitId, int protocolAngle) =>
        string.Create(CultureInfo.InvariantCulture, $"{Stx}{unitId}G{protocolAngle}{Cr}");

    public static bool TryGetHeader(string? response, out char unitId, out char command)
    {
        unitId = '\0';
        command = '\0';
        var fields = SplitFields(response);
        if (fields.Length < 2)
            return false;
        if (fields[0].Length != 1 || fields[1].Length != 1)
            return false;

        unitId = fields[0][0];
        command = fields[1][0];
        return true;
    }

    public static bool Matches(string? response, char expectedUnit, char expectedCommand) =>
        TryGetHeader(response, out var unitId, out var command)
        && unitId == expectedUnit
        && command == expectedCommand;

    /// <summary>True when the reply is <c>id,cmd,R</c> (accepted). False for <c>E</c> or garbage.</summary>
    public static bool TryParseAck(string? response, char expectedUnit, char expectedCommand, out bool accepted)
    {
        accepted = false;
        if (!Matches(response, expectedUnit, expectedCommand))
            return false;

        var fields = SplitFields(response);
        if (fields.Length < 3)
            return false;

        var status = fields[2];
        if (status.Equals("R", StringComparison.Ordinal))
        {
            accepted = true;
            return true;
        }

        if (status.Equals("E", StringComparison.Ordinal))
        {
            accepted = false;
            return true;
        }

        return false;
    }

    public static bool TryParsePosition(
        string? response,
        char expectedUnit,
        ProsistelProtocol protocol,
        out double degrees)
    {
        degrees = 0;
        if (!Matches(response, expectedUnit, '?'))
            return false;

        var fields = SplitFields(response);
        if (fields.Length < 3)
            return false;
        if (fields[2].Equals("E", StringComparison.Ordinal))
            return false;
        if (!double.TryParse(fields[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var raw))
            return false;

        degrees = raw / AngleMultiplier(protocol);
        return degrees is >= -1 and <= 500;
    }

    /// <summary>
    /// Pulls the first complete STX…CR (or comma-framed) reply out of a buffer that may
    /// also contain leftover CPM position frames.
    /// </summary>
    public static bool TryExtractFrame(string? buffer, out string frame, out string remainder)
    {
        frame = "";
        remainder = buffer ?? "";
        if (string.IsNullOrEmpty(buffer))
            return false;

        var start = buffer.IndexOf(Stx);
        if (start < 0)
            start = 0;

        var cr = buffer.IndexOf(Cr, start);
        if (cr < 0)
        {
            var trimmed = Normalize(buffer[start..]);
            if (SplitFields(trimmed).Length >= 2)
            {
                frame = trimmed;
                remainder = "";
                return true;
            }

            return false;
        }

        frame = Normalize(buffer[start..cr]);
        remainder = buffer[(cr + 1)..];
        return frame.Length > 0;
    }

    private static string[] SplitFields(string? response)
    {
        var text = Normalize(response);
        return text.Length == 0
            ? []
            : text.Split(',', StringSplitOptions.TrimEntries);
    }

    private static string Normalize(string? response)
    {
        if (string.IsNullOrWhiteSpace(response))
            return "";

        var text = response.Trim('\r', '\n', ' ');
        if (text.Length > 0 && text[0] == Stx)
            text = text[1..];
        return text.Trim();
    }
}
