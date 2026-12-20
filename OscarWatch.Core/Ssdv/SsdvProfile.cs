namespace OscarWatch.Core.Ssdv;

/// <summary>Receiver demodulator and satellite framing profile for SSDV reception.</summary>
public enum SsdvProfileId
{
    /// <summary>Automatically select profile from the focused satellite's transponder database entry.</summary>
    Auto = 0,

    /// <summary>Raw SSDV packet stream only (UDP feed from external demodulators or imported .ssdv / .bin files).</summary>
    PacketStreamOnly = 1,

    /// <summary>IO-86 (LAPAN-A2) and 1200-baud Bell 202 AFSK: IL2P and AX.25/SSDV framing.</summary>
    Io86Il2p1200 = 2,

    /// <summary>AMSAT-EA HADES family (SO-127, SO-131, SO-132): 200/800 baud FSK with 0xBF35 sync word.</summary>
    HadesFsk = 3,

    /// <summary>Geoscan fleet, 239Alferov and Lobachevsky: 9600 baud GFSK with PN9 whitening.</summary>
    GeoscanGfsk9600 = 4,

    /// <summary>AO-129 / AO-130 (Erminaz): 9600 baud GMSK.</summary>
    HadesGmsk9600 = 5,

    /// <summary>AO-123 (ASRTU-1), BY70-4 and JAMX01: 9600 bps BPSK with CCSDS concatenated FEC.</summary>
    Ao123Bpsk9600 = 6
}

/// <summary>Audio input channel configuration for SSDV live capture and WAV replay.</summary>
public enum SsdvInputChannelMode
{
    /// <summary>Single-channel real audio (FM/SSB audio or discriminator output).</summary>
    MonoAudio = 0,

    /// <summary>Two-channel complex I/Q baseband (for example SDR quadrature audio).</summary>
    StereoIq = 1
}

/// <summary>Maps satellite database mode strings to concrete SSDV demodulator/framing profiles.</summary>
public static class SsdvProfileResolver
{
    public static bool IsSsdvModeType(string? modeType)
    {
        if (string.IsNullOrWhiteSpace(modeType))
            return false;

        if (modeType.Contains("SSDV", StringComparison.OrdinalIgnoreCase))
            return true;

        return IsHadesLowRateFsk(modeType);
    }

    public static SsdvProfileId ResolveForModeType(string? modeType)
    {
        if (string.IsNullOrWhiteSpace(modeType))
            return SsdvProfileId.PacketStreamOnly;

        var t = modeType;
        if (t.Contains("BPSK", StringComparison.OrdinalIgnoreCase))
            return SsdvProfileId.Ao123Bpsk9600;

        if (t.Contains("IL2P", StringComparison.OrdinalIgnoreCase)
            || t.Contains("AFSK", StringComparison.OrdinalIgnoreCase))
            return SsdvProfileId.Io86Il2p1200;

        if (t.Contains("GFSK", StringComparison.OrdinalIgnoreCase))
            return SsdvProfileId.GeoscanGfsk9600;

        if (t.Contains("GMSK", StringComparison.OrdinalIgnoreCase))
        {
            // Sputnix USP (Luca and similar) is 2400 baud file transfer, not Erminaz 9k6 GMSK.
            if (t.Contains("2k4", StringComparison.OrdinalIgnoreCase)
                || t.Contains("2400", StringComparison.Ordinal)
                || t.Contains("USP", StringComparison.OrdinalIgnoreCase))
                return SsdvProfileId.PacketStreamOnly;

            return SsdvProfileId.HadesGmsk9600;
        }

        if (IsHadesLowRateFsk(t))
            return SsdvProfileId.HadesFsk;

        // Combined SSTV/SSDV labels, and modes marked for an external demodulator, are not HADES FSK.
        if (t.Contains("SSTV", StringComparison.OrdinalIgnoreCase)
            || t.Contains("external", StringComparison.OrdinalIgnoreCase))
            return SsdvProfileId.PacketStreamOnly;

        if (t.Contains("SSDV", StringComparison.OrdinalIgnoreCase))
            return SsdvProfileId.HadesFsk;

        return SsdvProfileId.PacketStreamOnly;
    }

    private static bool IsHadesLowRateFsk(string modeType) =>
        modeType.Contains("FSK", StringComparison.OrdinalIgnoreCase)
        && (modeType.Contains("200bps", StringComparison.OrdinalIgnoreCase)
            || modeType.Contains("800bps", StringComparison.OrdinalIgnoreCase)
            || modeType.Contains("200 bps", StringComparison.OrdinalIgnoreCase)
            || modeType.Contains("800 bps", StringComparison.OrdinalIgnoreCase));
}
