using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;

namespace OscarWatch.Rig;

/// <summary>
/// ID-5200 CI-V driver for dual-radio endpoints (one leg per radio).
/// Tunes the MAIN band in VFO mode. FM, FM-N and DV only; no split and no full duplex.
/// </summary>
public sealed class IcomId5200Driver : IcomCivDriverBase
{
    private static readonly byte[] SelectVfoMode = [0x07];
    private static readonly byte[] SetSimplex = [0x0F, 0x10];

    public IcomId5200Driver(string port, int baudRate, string civAddressHex, int catDelayMs = 50)
        : base(RigType.IcomId5200, port, baudRate, civAddressHex, catDelayMs)
    {
    }

    internal IcomId5200Driver(IIcomCivTransport transport)
        : base(RigType.IcomId5200, transport)
    {
    }

    public override bool SupportsTracking => true;
    public override bool SupportsVfoExchange => false;

    public override void SetSatelliteMode(bool on)
    {
    }

    public override void SetSplitOn(bool on)
    {
        if (!on)
            WriteWithRetry(SetSimplex);
    }

    // A repeater offset left on from terrestrial use would move the uplink away from the satellite.
    public override void SetMode(string mode)
    {
        base.SetMode(mode);
        WriteWithRetry(SetSimplex);
    }

    protected override IEnumerable<byte[]> GetSetModeCommands(string mode)
    {
        if (TransponderCatModes.IsDigitalVoice(mode))
            return [[0x06, 0x17, 0x01]];

        return TransponderCatModes.Normalize(mode) switch
        {
            "FMN" => [[0x06, 0x05, 0x02]],
            "FM" or "DATA-FM" => [[0x06, 0x05, 0x01]],
            _ => []
        };
    }

    // The 07 A/B band commands also move MAIN (the transmit band), so only VFO mode is selected.
    protected override byte[] VfoSelectCommand(RigVfo operational) => SelectVfoMode;

    // CI-V frequency resolution is 250 Hz (100 Hz digit 0, 2, 5 or 7).
    protected override long NormalizeFrequencyHz(long hz) => (hz + 125) / 250 * 250;

    protected override bool IsFrequencyAllowedHz(long hz) =>
        hz is >= 144_000_000 and <= 148_000_000
            or >= 430_000_000 and <= 450_000_000;
}
