using System.Globalization;
using System.Text;

namespace OscarWatch.Core.N3fjp;

/// <summary>
/// Builds N3FJP TCP API commands. See http://www.n3fjp.com/help/api.html
/// </summary>
public static class N3fjpMessage
{
    public const string CommandTerminator = "\r\n";

    public static string Program() => "<CMD><PROGRAM></CMD>" + CommandTerminator;

    /// <summary>
    /// Imports one ADIF record into the open N3FJP log. Requires API 2.0 or later.
    /// The ADIF body is sent as-is; N3FJP writes it as an ADIF file and imports it.
    /// </summary>
    public static string AddAdifRecord(string adifRecord)
    {
        var payload = (adifRecord ?? "").Trim();
        return "<CMD><ADDADIFRECORD>" + payload + "</ADDADIFRECORD></CMD>" + CommandTerminator;
    }
}

/// <summary>One complete <c>&lt;CMD&gt;...&lt;/CMD&gt;</c> block from the N3FJP API stream.</summary>
public sealed record N3fjpApiBlock(string CommandId, string Body);

public static class N3fjpApiParser
{
    public static IReadOnlyList<N3fjpApiBlock> ExtractBlocks(string buffer, out string remainder)
    {
        remainder = buffer ?? "";
        var blocks = new List<N3fjpApiBlock>();
        while (true)
        {
            var start = remainder.IndexOf("<CMD>", StringComparison.OrdinalIgnoreCase);
            if (start < 0)
                return blocks;

            if (start > 0)
                remainder = remainder[start..];

            var end = remainder.IndexOf("</CMD>", StringComparison.OrdinalIgnoreCase);
            if (end < 0)
                return blocks;

            var inner = remainder[5..end];
            remainder = remainder[(end + 6)..];
            blocks.Add(new N3fjpApiBlock(ReadCommandId(inner), inner));
        }
    }

    public static string ReadCommandId(string inner)
    {
        if (string.IsNullOrWhiteSpace(inner))
            return "";

        var text = inner.TrimStart();
        if (text.StartsWith('<'))
        {
            var close = text.IndexOf('>');
            if (close <= 1)
                return "";
            return text[1..close].Trim().ToUpperInvariant();
        }

        var tag = text.IndexOf('<');
        return (tag < 0 ? text : text[..tag]).Trim().ToUpperInvariant();
    }

    public static string ReadTag(string inner, string tag)
    {
        if (string.IsNullOrEmpty(inner) || string.IsNullOrEmpty(tag))
            return "";

        var open = "<" + tag + ">";
        var close = "</" + tag + ">";
        var start = inner.IndexOf(open, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
            return "";

        start += open.Length;
        var end = inner.IndexOf(close, start, StringComparison.OrdinalIgnoreCase);
        if (end < 0)
            return "";

        return inner[start..end].Trim();
    }

    public static bool IsCommandNotFound(N3fjpApiBlock block) =>
        string.Equals(block.CommandId, "CMD_NOT_FOUND", StringComparison.OrdinalIgnoreCase);

    public static bool TryReadProgram(N3fjpApiBlock block, out N3fjpProgramInfo info)
    {
        info = default;
        if (!string.Equals(block.CommandId, "PROGRAMRESPONSE", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(block.CommandId, "PROGRAM", StringComparison.OrdinalIgnoreCase))
            return false;

        var program = FirstNonEmpty(ReadTag(block.Body, "PGM"), ReadTag(block.Body, "PROGRAM"), ReadTag(block.Body, "VALUE"));
        var version = FirstNonEmpty(ReadTag(block.Body, "VER"), ReadTag(block.Body, "VERSION"));
        var apiVersion = FirstNonEmpty(ReadTag(block.Body, "APIVER"), ReadTag(block.Body, "APIVERSION"));
        info = new N3fjpProgramInfo(program, version, apiVersion);
        return program.Length > 0 || apiVersion.Length > 0;
    }

    public static bool ApiSupportsAddAdifRecord(string? apiVersion)
    {
        if (!TryParseApiVersion(apiVersion, out var version))
            return false;

        return version >= 2.0;
    }

    public static bool TryParseApiVersion(string? apiVersion, out double version)
    {
        version = 0;
        if (string.IsNullOrWhiteSpace(apiVersion))
            return false;

        return double.TryParse(apiVersion.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out version);
    }

    /// <summary>
    /// ADDADIFRECORD may answer with ADDADIFRECORDRESPONSE. A VALUE of 0 means the record was not added.
    /// A missing VALUE is treated as success when the response command is present.
    /// </summary>
    public static bool AddAdifRecordSucceeded(N3fjpApiBlock block, out string error)
    {
        error = "";
        if (IsCommandNotFound(block))
        {
            error = "N3FJP does not support ADDADIFRECORD. Amateur Contact Log 7.0.5 or later is needed.";
            return false;
        }

        if (!string.Equals(block.CommandId, "ADDADIFRECORDRESPONSE", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(block.CommandId, "ADDADIFRECORD", StringComparison.OrdinalIgnoreCase))
        {
            error = "N3FJP did not confirm the ADIF import.";
            return false;
        }

        var value = ReadTag(block.Body, "VALUE");
        if (value.Length == 0)
            return true;

        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) && count <= 0)
        {
            error = "N3FJP did not add the QSO.";
            return false;
        }

        return true;
    }

    private static string FirstNonEmpty(params string[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
                return value.Trim();
        }

        return "";
    }
}

public readonly record struct N3fjpProgramInfo(string Program, string Version, string ApiVersion)
{
    public string Describe()
    {
        var sb = new StringBuilder();
        if (Program.Length > 0)
            sb.Append(Program);
        if (Version.Length > 0)
        {
            if (sb.Length > 0)
                sb.Append(' ');
            sb.Append(Version);
        }

        if (ApiVersion.Length > 0)
        {
            if (sb.Length > 0)
                sb.Append(", API ");
            else
                sb.Append("API ");
            sb.Append(ApiVersion);
        }

        return sb.ToString();
    }
}
