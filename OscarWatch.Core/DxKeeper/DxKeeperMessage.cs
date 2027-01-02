using System.Text;
using OscarWatch.Core.Logbook;

namespace OscarWatch.Core.DxKeeper;

/// <summary>
/// Builds DXKeeper TCP directives. See
/// http://www.dxlabsuite.com/dxkeeper/DXKeeper%20TCPIP%20Messages.pdf
/// </summary>
public static class DxKeeperMessage
{
    public static string Log(string adifRecord)
    {
        var parameters = (adifRecord ?? "").Trim();
        var sb = new StringBuilder();
        AppendField(sb, "command", "log");
        AppendField(sb, "parameters", parameters);
        return sb.ToString();
    }

    private static void AppendField(StringBuilder sb, string tag, string value)
    {
        sb.Append('<').Append(tag).Append(':').Append(value.Length).Append('>').Append(value);
    }
}
