using OscarWatch.Core.Radio;
using OscarWatch.Rig;

namespace OscarWatch.Tests;

internal sealed class RecordingKenwoodCatTransport : IKenwoodCatTransport
{
    /// <summary>Watts returned for <c>PC;</c> reads (TS-2000 transmit power, 005–100).</summary>
    public int RfPowerWatts { get; set; } = 50;

    /// <summary>MAIN (or VFO A when destination is MAIN) frequency in Hz.</summary>
    public long FaHz { get; set; } = 435_750_000;
    public string? FaReplyOverride { get; init; }

    /// <summary>SUB frequency in Hz when using TS-790 <c>DC1</c> destination.</summary>
    public long SubFaHz { get; set; } = 145_900_000;

    public long FbHz { get; set; } = 145_900_000;
    public bool SatelliteStatusOn { get; set; } = true;

    /// <summary>
    /// When false, <c>SA1010110;</c> does not force <see cref="SatelliteStatusOn"/> so unconfirmed SATL can be tested.
    /// </summary>
    public bool AutoConfirmSatelliteOnSet { get; set; } = true;

    /// <summary>When true, set commands fail (simulates write / ?; rejection).</summary>
    public bool FailSets { get; set; }

    /// <summary>Command prefixes (e.g. <c>SM</c>, <c>TO0</c>) that return false from set sends.</summary>
    public HashSet<string> RejectedPrefixes { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Optional per-command rejection hook for tests (return true to reject).</summary>
    public Func<string, bool>? ShouldRejectSet { get; set; }

    public char MainVfoSelect { get; set; } = '0';
    public char SubVfoSelect { get; set; } = '0';
    public List<string> SentCommands { get; } = [];
    public bool IsOpen { get; private set; }

    /// <summary>TS-790 destination: true when CTRL is on SUB (<c>DC1;</c>).</summary>
    public bool DestinationIsSub { get; set; }

    /// <summary>When true, <c>DC;</c> returns no reply so a forced select falls back to a set.</summary>
    public bool FailDestinationQuery { get; set; }

    private bool _ctrlOnSubReceiver;

    public void Open() => IsOpen = true;

    /// <summary>Simulates RTS flow control: RTS cannot be used for PTT.</summary>
    public bool RtsFlowControl { get; init; }

    public List<(bool UseRts, bool Assert)> HandshakeLines { get; } = [];

    public bool TrySetHandshakeLine(bool useRts, bool assert)
    {
        if (!IsOpen || (useRts && RtsFlowControl))
            return false;

        HandshakeLines.Add((useRts, assert));
        return true;
    }

    public bool SendFireAndForget(string command, int postDelayMs = 50) =>
        SendCommand(command, postDelayMs);

    public bool SendCommand(string command, int postDelayMs = 50)
    {
        var normalized = Normalize(command);
        SentCommands.Add(normalized);
        if (FailSets || IsRejected(normalized))
            return false;

        ApplySatelliteModeCommand(normalized);
        ApplySetFrequency(normalized);
        ApplyDcCommand(normalized);
        ApplyVfoSelectCommand(normalized);
        return true;
    }

    private bool IsRejected(string normalized) =>
        ShouldRejectSet?.Invoke(normalized) == true
        || FailSets
        || (RejectedPrefixes.Count > 0
            && RejectedPrefixes.Any(prefix =>
                normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));

    public string? Transact(string command, int postDelayMs = 50)
    {
        var normalized = Normalize(command);
        SentCommands.Add(normalized);
        ApplySatelliteModeCommand(normalized);
        ApplyDcCommand(normalized);
        ApplyVfoSelectCommand(normalized);
        return normalized switch
        {
            "SA1010110;" => SatelliteStatusOn ? "SA1;" : "SA0;",
            "SA1010000;" => SatelliteStatusOn ? "SA1;" : "SA0;",
            "SA1011110;" => SatelliteStatusOn ? "SA1;" : "SA0;",
            "SA1011000;" => SatelliteStatusOn ? "SA1;" : "SA0;",
            "SA0010000;" => "SA0;",
            "SA0;" => "SA0;",
            "RX;" => "RX0;",
            "SA;" => SatelliteStatusOn ? "SA1;" : "SA0;",
            "FR;" => $"FR{(_ctrlOnSubReceiver ? SubVfoSelect : MainVfoSelect)};",
            "FA;" => FaReplyOverride ?? KenwoodCatCodec.BuildSetFrequencyCommand('A', DestinationIsSub ? SubFaHz : FaHz),
            "FB;" => KenwoodCatCodec.BuildSetFrequencyCommand('B', FbHz),
            "PC;" => $"PC{RfPowerWatts:D3};",
            "ID;" => $"ID{KenwoodTs790CatCodec.ModelId};",
            "DC;" => FailDestinationQuery ? null : DestinationIsSub ? "DC1;" : "DC0;",
            _ when TryRememberPowerSet(normalized) => normalized,
            _ => KenwoodCatCodec.IsReadCommand(normalized) || KenwoodTs790CatCodec.IsReadCommand(normalized)
                ? null
                : normalized
        };
    }

    public void Dispose() => IsOpen = false;

    private bool TryRememberPowerSet(string normalized)
    {
        if (!normalized.StartsWith("PC", StringComparison.OrdinalIgnoreCase) || normalized == "PC;")
            return false;
        if (KenwoodCatCodec.TryParsePowerWatts(normalized, out var watts))
            RfPowerWatts = watts;
        return true;
    }

    private void ApplySatelliteModeCommand(string normalized)
    {
        if (normalized is "SA0010000;" or "SA0;")
            SatelliteStatusOn = false;
        else if (AutoConfirmSatelliteOnSet
            && normalized is "SA1010110;" or "SA1010000;" or "SA1011110;" or "SA1011000;")
            SatelliteStatusOn = true;
    }

    private void ApplySetFrequency(string normalized)
    {
        if (KenwoodCatCodec.TryParseFrequencyHz(normalized, out var hz) && hz > 0)
        {
            if (normalized.StartsWith("FA", StringComparison.OrdinalIgnoreCase))
            {
                if (DestinationIsSub)
                    SubFaHz = hz;
                else
                    FaHz = hz;
            }
            else if (normalized.StartsWith("FB", StringComparison.OrdinalIgnoreCase))
            {
                FbHz = hz;
            }
        }
    }

    private void ApplyDcCommand(string normalized)
    {
        if (!normalized.StartsWith("DC", StringComparison.OrdinalIgnoreCase) || normalized.Length < 4)
            return;

        // TS-790: DC0; / DC1;
        if (normalized.Length == 4 && normalized[2] is '0' or '1')
        {
            DestinationIsSub = normalized[2] == '1';
            _ctrlOnSubReceiver = DestinationIsSub;
            return;
        }

        // TS-2000: DCp1p2; CTRL on sub when p2 == '1'
        if (normalized.Length >= 5)
        {
            _ctrlOnSubReceiver = normalized[3] == '1';
            DestinationIsSub = _ctrlOnSubReceiver;
        }
    }

    private void ApplyVfoSelectCommand(string normalized)
    {
        if (!normalized.StartsWith("FR", StringComparison.OrdinalIgnoreCase) || normalized.Length < 4)
            return;

        var select = normalized[2];
        if (select is < '0' or > '9')
            return;

        if (_ctrlOnSubReceiver)
            SubVfoSelect = select;
        else
            MainVfoSelect = select;
    }

    private static string Normalize(string command)
    {
        var cmd = command.Trim();
        return cmd.EndsWith(';') ? cmd : cmd + ";";
    }
}
