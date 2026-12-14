namespace OscarWatch.Core.Ssdv;

/// <summary>Receiver demodulator and satellite framing profile for SSDV reception.</summary>
public enum SsdvProfileId
{
    /// <summary>Automatically select profile from the focused satellite's transponder database entry.</summary>
    Auto = 0,

    /// <summary>Raw SSDV packet stream only (UDP feed or imported .ssdv / .bin files).</summary>
    PacketStreamOnly = 1,

    /// <summary>IO-86 (LAPAN-A2): 1200 baud AFSK with IL2P framing.</summary>
    Io86Il2p1200 = 2,

    /// <summary>AMSAT-EA HADES family (SO-127, etc.): low-rate FSK with 0xBF35 sync word.</summary>
    HadesFsk = 3,

    /// <summary>Geoscan-2/4/5 and 239Alferov: 9600 baud GFSK with PN9 whitening.</summary>
    GeoscanGfsk9600 = 4,

    /// <summary>AO-129 / AO-130 (HADES-ICM / HADES-R): 9600 baud GMSK.</summary>
    HadesGmsk9600 = 5,

    /// <summary>AO-123 (ASRTU-1) and BY70-4: 9600 bps BPSK with CCSDS concatenated FEC.</summary>
    Ao123Bpsk9600 = 6
}

/// <summary>Audio input channel configuration for SSDV live capture and WAV replay.</summary>
public enum SsdvInputChannelMode
{
    /// <summary>Single-channel real audio (FM/SSB audio or discriminator / 9600-DATA output).</summary>
    MonoAudio = 0,

    /// <summary>Two-channel complex I/Q baseband (required for wide-band 9k6 BPSK via SDR).</summary>
    StereoIq = 1
}

/// <summary>Maps satellite database mode strings to concrete SSDV demodulator/framing profiles.</summary>
public static class SsdvProfileResolver
{
    public static bool IsSsdvModeType(string? modeType) =>
        !string.IsNullOrWhiteSpace(modeType)
        && modeType.Contains("SSDV", StringComparison.OrdinalIgnoreCase);

    public static SsdvProfileId ResolveForModeType(string? modeType)
    {
        if (string.IsNullOrWhiteSpace(modeType))
            return SsdvProfileId.PacketStreamOnly;

        var t = modeType;
        if (t.Contains("BPSK", StringComparison.OrdinalIgnoreCase))
            return SsdvProfileId.Ao123Bpsk9600;
        if (t.Contains("IL2P", StringComparison.OrdinalIgnoreCase))
            return SsdvProfileId.Io86Il2p1200;
        if (t.Contains("GFSK", StringComparison.OrdinalIgnoreCase))
            return SsdvProfileId.GeoscanGfsk9600;
        if (t.Contains("GMSK", StringComparison.OrdinalIgnoreCase))
            return SsdvProfileId.HadesGmsk9600;
        if (t.Contains("SSDV", StringComparison.OrdinalIgnoreCase))
            return SsdvProfileId.HadesFsk;

        return SsdvProfileId.PacketStreamOnly;
    }

    public static bool RequiresComplexIq(SsdvProfileId profile) =>
        profile == SsdvProfileId.Ao123Bpsk9600;
}
