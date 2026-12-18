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

    /// <summary>AMSAT-EA HADES family (SO-127, etc.): 200/800 baud FSK with 0xBF35 sync word.</summary>
    HadesFsk = 3
}

/// <summary>Audio input channel configuration for SSDV live capture and WAV replay.</summary>
public enum SsdvInputChannelMode
{
    /// <summary>Single-channel real audio (FM/SSB audio or discriminator output).</summary>
    MonoAudio = 0,

    /// <summary>Two-channel complex I/Q baseband (e.g. SDR quadrature audio output).</summary>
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
        if (t.Contains("9k6", StringComparison.OrdinalIgnoreCase)
            || t.Contains("BPSK", StringComparison.OrdinalIgnoreCase)
            || t.Contains("GFSK", StringComparison.OrdinalIgnoreCase)
            || t.Contains("GMSK", StringComparison.OrdinalIgnoreCase))
        {
            return SsdvProfileId.PacketStreamOnly;
        }

        if (t.Contains("IL2P", StringComparison.OrdinalIgnoreCase)
            || t.Contains("AFSK", StringComparison.OrdinalIgnoreCase))
        {
            return SsdvProfileId.Io86Il2p1200;
        }

        if (t.Contains("SSDV", StringComparison.OrdinalIgnoreCase))
            return SsdvProfileId.HadesFsk;

        return SsdvProfileId.PacketStreamOnly;
    }
}
