using OscarWatch.Core.Models;

namespace OscarWatch.Rig;

/// <summary>
/// IC-820 / IC-820H CI-V. Band access is reversed vs later Icoms: D0 is Sub, D1 is Main.
/// Satellite mode puts the uplink on Main and the downlink on Sub. No satellite-mode CAT,
/// split CAT, or CTCSS CAT. Front-panel SAT only.
/// </summary>
public sealed class IcomIc820Driver : IcomCivDriverBase
{
    private bool _satelliteModeActive;

    public IcomIc820Driver(string port, int baudRate, string civAddressHex, int catDelayMs = 50)
        : base(RigType.IcomIc820, port, baudRate, civAddressHex, catDelayMs)
    {
    }

    internal IcomIc820Driver(IIcomCivTransport transport)
        : base(RigType.IcomIc820, transport)
    {
    }

    public override bool SupportsTracking => true;

    public override void SetSatelliteMode(bool on)
    {
        // The IC-820H CI-V command table has no satellite-mode toggle.
        if (_satelliteModeActive != on)
            InvalidateSelectedVfo();
        _satelliteModeActive = on;
    }

    public override void SetSplitOn(bool on)
    {
        // Manual: the sub band cannot perform split, duplex, or offset.
    }

    public override void SetToneOn(bool on)
    {
    }

    public override void SetToneSquelchOn(bool on)
    {
    }

    public override void SetToneHz(double hz, bool squelchTone)
    {
    }

    /// <summary>
    /// After SAT on, select the OscarWatch receive VFO so software state matches the radio.
    /// On this radio that is the Sub band (downlink).
    /// </summary>
    public void EstablishSatelliteVfoState()
    {
        SelectVfo(RigVfo.Main, force: true);
    }

    /// <summary>
    /// In satellite mode the radio uses Main for uplink and Sub for downlink, so OscarWatch
    /// Main (RX) maps to radio Sub and OscarWatch Sub (TX) maps to radio Main.
    /// </summary>
    protected override RigVfo MapOperationalVfo(RigVfo vfo) =>
        !_satelliteModeActive
            ? vfo
            : vfo switch
            {
                RigVfo.Main => RigVfo.Sub,
                RigVfo.Sub => RigVfo.Main,
                _ => vfo
            };

    /// <summary>IC-820 command table: 07 D0 accesses Sub, 07 D1 accesses Main.</summary>
    protected override byte[] VfoSelectCommand(RigVfo operational) => operational switch
    {
        RigVfo.VfoA => [0x07, 0x00],
        RigVfo.VfoB => [0x07, 0x01],
        RigVfo.Main => [0x07, 0xD1],
        RigVfo.Sub => [0x07, 0xD0],
        _ => [0x07, 0x00]
    };

    protected override bool IsFrequencyAllowedHz(long hz) =>
        hz is >= 144_000_000 and <= 148_000_000
            or >= 430_000_000 and <= 450_000_000;
}
