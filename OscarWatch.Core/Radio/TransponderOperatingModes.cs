using OscarWatch.Core.CwDecode;
using OscarWatch.Core.Models;

namespace OscarWatch.Core.Radio;

public readonly record struct OperatingStyleOffsets(double RxKHz, double TxKHz)
{
    public bool Matches(OperatingStyleOffsets other) =>
        Math.Abs(RxKHz - other.RxKHz) < 0.0005 && Math.Abs(TxKHz - other.TxKHz) < 0.0005;
}

/// <summary>Voice/CW operating-style overrides for linear SSB transponder modes.</summary>
public static class TransponderOperatingModes
{
    public static bool SupportsCwUplinkToggle(SatelliteTransponderMode mode)
    {
        if (mode.IsBeaconOnly || mode.UplinkKHz <= 0 || mode.IsFmMode)
            return false;

        if (IsCw(mode.UplinkMode))
            return false;

        return IsLinearSideband(mode.DownlinkMode) && IsLinearSideband(mode.UplinkMode);
    }

    public static string GetEffectiveUplinkMode(SatelliteTransponderMode mode, bool cwUplink) =>
        cwUplink && SupportsCwUplinkToggle(mode) ? "CW" : mode.UplinkMode;

    public static string GetEffectiveDownlinkMode(
        SatelliteTransponderMode mode,
        bool cwUplink,
        bool cwKeepSidebandDownlink) =>
        cwUplink && SupportsCwUplinkToggle(mode) && !cwKeepSidebandDownlink
            ? "CW"
            : mode.DownlinkMode;

    public static (string Uplink, string Downlink) GetEffectiveModes(
        SatelliteTransponderMode mode,
        bool cwUplink,
        bool cwKeepSidebandDownlink = false) =>
        (GetEffectiveUplinkMode(mode, cwUplink),
            GetEffectiveDownlinkMode(mode, cwUplink, cwKeepSidebandDownlink));

    /// <summary>
    /// Move between the SSB dial and the CW carrier at the chosen audio pitch. A receiver
    /// left in SSB already hears that pitch, but TX must still move to the translated carrier.
    /// </summary>
    public static OperatingStyleOffsets CarryOffsets(
        SatelliteTransponderMode mode,
        OperatingStyleOffsets live,
        bool toCw,
        bool keepSidebandDownlink,
        int pitchHz)
    {
        var sideband = CwUplinkAlignCalculator.ResolveReceiveSidebandSign(mode.DownlinkMode);
        var downlinkDelta = sideband * (toCw ? pitchHz : -pitchHz) / 1000.0;
        var uplinkDelta = mode.DopplerCorrection == DopplerCorrection.Reverse ? -downlinkDelta : downlinkDelta;
        return new OperatingStyleOffsets(
            keepSidebandDownlink ? live.RxKHz : live.RxKHz + downlinkDelta,
            live.TxKHz + uplinkDelta);
    }

    private static bool IsLinearSideband(string mode)
    {
        var upper = mode.Trim().ToUpperInvariant();
        return upper is "USB" or "LSB";
    }

    private static bool IsCw(string mode) =>
        mode.Trim().Equals("CW", StringComparison.OrdinalIgnoreCase);
}
