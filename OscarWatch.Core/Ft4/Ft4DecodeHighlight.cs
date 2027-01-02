namespace OscarWatch.Core.Ft4;

public enum Ft4DecodeHighlightKind
{
    None = 0,
    CallingMe,
    Replying,
    Cq,
    NewCall,
    NewGrid,
    PounceTarget,
    NewOnSatellite
}

/// <summary>
/// Which decode rows are painted. A station addressing us is "calling me".
/// Once that station is the QSO partner, their lines are "replying" instead,
/// and they stay that way after the contact. They are not painted as "calling me"
/// when the partner is cleared.
/// A callsign not yet in the logbook is "new call", including when they are calling CQ,
/// so a first CQ is not lost among the others.
/// When a satellite is focused, a callsign already in the logbook but not yet worked
/// on that satellite in the current FT4 or FT8 mode is "new on this satellite".
/// That shade ranks above CQ, so a CQ from such a station still stands out.
/// A CQ from a station already worked on this satellite uses the CQ shade.
/// A grid not yet in the logbook is "new grid".
/// Lines from an armed wait-and-pounce target rank above new call, new on this satellite, and new grid.
/// </summary>
public static class Ft4DecodeHighlight
{
    public const string DefaultCallingMeColour = "#66E6B15A";
    public const string DefaultReplyingColour = "#665CB88A";
    public const string DefaultNewCallColour = "#664D9DE8";
    public const string DefaultNewOnSatelliteColour = "#66D9783A";
    public const string DefaultNewGridColour = "#66C07AD0";
    public const string DefaultCqColour = "#6678C8E0";
    public const string DefaultPounceColour = "#66E06A8C";

    /// <summary>Text on a line this station transmitted. White, matching the previous fixed colour.</summary>
    public const string DefaultTxTextColour = "#FFFFFFFF";

    public static Ft4DecodeHighlightKind Classify(
        Ft4DecodedMessage message,
        string? myCall,
        string? partnerCall,
        IReadOnlySet<string>? workedCalls = null,
        IReadOnlySet<string>? workedGridFields = null,
        IReadOnlySet<string>? finishedPartners = null,
        Ft4PounceTarget? pounceTarget = null,
        IReadOnlySet<string>? workedOnThisSatellite = null)
    {
        if (!message.IsReceiveActivity || message.IsRejected)
            return Ft4DecodeHighlightKind.None;

        var mine = Ft4MessageCodec.NormalizeCall(myCall ?? "");
        if (mine.Length > 0
            && !string.IsNullOrWhiteSpace(message.CallTo)
            && message.CallTo.Equals(mine, StringComparison.OrdinalIgnoreCase))
        {
            var partner = Ft4MessageCodec.NormalizeCall(partnerCall ?? "");
            var from = Ft4MessageCodec.NormalizeCall(message.CallDe ?? "");
            // A compound partner's home call on a report (R1CR for SM/R1CR) is still
            // that station, so paint it as replying rather than a new caller.
            if (partner.Length > 0
                && from.Length > 0
                && Ft4MessageCodec.IsSameStation(partner, from))
            {
                return Ft4DecodeHighlightKind.Replying;
            }

            if (from.Length > 0
                && finishedPartners is not null
                && (finishedPartners.Contains(from)
                    || finishedPartners.Any(done => Ft4MessageCodec.IsSameStation(done, from))))
            {
                return Ft4DecodeHighlightKind.Replying;
            }

            return Ft4DecodeHighlightKind.CallingMe;
        }

        var de = Ft4MessageCodec.NormalizeCall(message.CallDe ?? "");
        if (de.Length == 0 || (mine.Length > 0 && de.Equals(mine, StringComparison.Ordinal)))
            return Ft4DecodeHighlightKind.None;

        // "LY1R 73" used to parse 73 as CallDe; even if that slips through, 73 is not a station.
        if (!Ft4MessageCodec.IsStationCall(de))
            return Ft4DecodeHighlightKind.None;

        if (pounceTarget is not null && pounceTarget.IsFrom(message))
            return Ft4DecodeHighlightKind.PounceTarget;

        if (workedCalls is not null && !workedCalls.Contains(de))
            return Ft4DecodeHighlightKind.NewCall;

        if (workedOnThisSatellite is not null && !workedOnThisSatellite.Contains(de))
            return Ft4DecodeHighlightKind.NewOnSatellite;

        if (Ft4MessageCodec.IsCq(message.CallTo))
            return Ft4DecodeHighlightKind.Cq;

        var field = GridField(message.Extra);
        if (field is not null
            && workedGridFields is not null
            && !workedGridFields.Contains(field))
        {
            return Ft4DecodeHighlightKind.NewGrid;
        }

        return Ft4DecodeHighlightKind.None;
    }

    /// <summary>Four-character Maidenhead field from an FT4 extra token, or null.</summary>
    public static string? GridField(string? extra)
    {
        if (!Ft4MessageCodec.IsGrid(extra)
            || Ft4MessageCodec.IsClosing(extra)
            || Ft4MessageCodec.IsReport(extra))
        {
            return null;
        }

        var grid = extra!.Trim().ToUpperInvariant();
        return grid.Length >= 4 ? grid[..4] : null;
    }

    /// <summary>Returns #AARRGGBB, or null when <paramref name="text"/> is not a colour.</summary>
    public static string? NormalizeColour(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var hex = text.Trim();
        if (hex.StartsWith('#'))
            hex = hex[1..];

        if (hex.Length is not (3 or 4 or 6 or 8))
            return null;

        foreach (var c in hex)
        {
            if (!Uri.IsHexDigit(c))
                return null;
        }

        if (hex.Length == 3)
            hex = $"FF{hex[0]}{hex[0]}{hex[1]}{hex[1]}{hex[2]}{hex[2]}";
        else if (hex.Length == 4)
            hex = $"{hex[0]}{hex[0]}{hex[1]}{hex[1]}{hex[2]}{hex[2]}{hex[3]}{hex[3]}";
        else if (hex.Length == 6)
            hex = "FF" + hex;

        return "#" + hex.ToUpperInvariant();
    }
}
