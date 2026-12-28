namespace OscarWatch.Core.Models;

public enum RigType
{
    None,
    IcomIc910,
    IcomIc9100,
    IcomIc9700,
    IcomIc821h,
    /// <summary>Icom IC-820 / IC-820H (single-radio full duplex; SAT Main=TX / Sub=RX).</summary>
    IcomIc820,
    IcomIc705,
    IcomIc7300,
    IcomIc905,
    IcomIc7100,
    IcomIc706,
    IcomIc706Mkii,
    IcomIc706MkiiG,
    YaesuFt847,
    YaesuFt817,
    YaesuFt818,
    YaesuFt991,
    YaesuFt991a,
    YaesuFtx1,
    KenwoodTs2000,
    /// <summary>Kenwood TS-790A/E (single-radio full duplex; MAIN TX / SUB RX).</summary>
    KenwoodTs790,
    KenwoodThD74,
    KenwoodThD75,
    /// <summary>SDR application rigctl TCP server (dual-radio downlink only).</summary>
    SdrRigCtlTcp,
    /// <summary>FlexRadio SmartSDR TCP/IP API (single-radio full duplex).</summary>
    FlexSmartSdr,
    Dummy,
    /// <summary>Yaesu FT-857 / FT-857D (dual-radio leg; FT-817 five-byte CAT).</summary>
    YaesuFt857,
    /// <summary>Kenwood TS-990S (dual-radio leg; COM or LAN).</summary>
    KenwoodTs990s,
    /// <summary>Kenwood TS-890S (dual-radio leg; COM or LAN).</summary>
    KenwoodTs890s,
    /// <summary>Kenwood TS-590S (dual-radio leg; COM only).</summary>
    KenwoodTs590s,
    /// <summary>Kenwood TS-590SG (dual-radio leg; COM only).</summary>
    KenwoodTs590sg,
    /// <summary>SDR Console receiver 1 via serial Kenwood CAT, standalone or dual downlink.</summary>
    SdrConsole,
    /// <summary>Icom ID-5200 (dual-radio leg; FM/DV on 2 m and 70 cm, no full duplex).</summary>
    IcomId5200
}
