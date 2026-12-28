using OscarWatch.Core.Models;

namespace OscarWatch.Core.Radio;

/// <summary>
/// Session-only exchange of the dual-radio downlink and uplink endpoints.
/// Settings stay as saved; the rig controller receives a clone with the legs swapped.
/// </summary>
public static class DualRadioLegSwap
{
    /// <summary>
    /// Swap is offered only when both legs are ordinary dual-radio radios.
    /// SDR is downlink-only and Dummy is uplink-only, so those layouts cannot exchange roles.
    /// </summary>
    public static bool CanSwap(RigSettings? rig) =>
        rig is { Enabled: true, DualRadioEnabled: true }
        && RigSettings.IsDualCapableSerialEndpoint(rig.Downlink.Type)
        && RigSettings.IsDualCapableSerialEndpoint(rig.Uplink.Type);

    public static RigSettings ForController(RigSettings source, bool swapped)
    {
        if (!swapped || !CanSwap(source))
            return source;

        var copy = source.Clone();
        (copy.Downlink, copy.Uplink) = (copy.Uplink, copy.Downlink);
        return copy;
    }

    public static string Describe(RigType type) => type switch
    {
        RigType.None => "none",
        RigType.IcomIc910 => "IC-910",
        RigType.IcomIc9100 => "IC-9100",
        RigType.IcomIc9700 => "IC-9700",
        RigType.IcomIc821h => "IC-821H",
        RigType.IcomIc820 => "IC-820",
        RigType.IcomIc705 => "IC-705",
        RigType.IcomIc7300 => "IC-7300",
        RigType.IcomIc905 => "IC-905",
        RigType.IcomIc7100 => "IC-7100",
        RigType.IcomId5200 => "ID-5200",
        RigType.IcomIc706 => "IC-706",
        RigType.IcomIc706Mkii => "IC-706MkII",
        RigType.IcomIc706MkiiG => "IC-706MkIIG",
        RigType.YaesuFt847 => "FT-847",
        RigType.YaesuFt817 => "FT-817",
        RigType.YaesuFt818 => "FT-818",
        RigType.YaesuFt991 => "FT-991",
        RigType.YaesuFt991a => "FT-991A",
        RigType.YaesuFtx1 => "FTX-1",
        RigType.YaesuFt857 => "FT-857",
        RigType.KenwoodTs2000 => "TS-2000",
        RigType.KenwoodTs790 => "TS-790",
        RigType.KenwoodThD74 => "TH-D74",
        RigType.KenwoodThD75 => "TH-D75",
        RigType.KenwoodTs990s => "TS-990S",
        RigType.KenwoodTs890s => "TS-890S",
        RigType.KenwoodTs590s => "TS-590S",
        RigType.KenwoodTs590sg => "TS-590SG",
        RigType.SdrRigCtlTcp => "SDR",
        RigType.SdrConsole => "SDR Console",
        RigType.FlexSmartSdr => "FlexRadio",
        RigType.Dummy => "Dummy",
        _ => type.ToString()
    };
}
