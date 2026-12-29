using System.Globalization;
using OscarWatch.Core.Models;

namespace OscarWatch.Core.Radio;

/// <summary>
/// Converts between the on-air (RF) frequency and the intermediate frequency (IF) a radio
/// tunes behind an external transverter or LNB. Doppler is always computed on RF first.
/// </summary>
public static class TransverterConverter
{
    /// <summary>Upper bound for any entered frequency (300 GHz), matching the database editor.</summary>
    public const long MaxFrequencyHz = 300_000_000_000;

    public const double MaxCalibrationPpm = 1_000;

    /// <summary>
    /// False for radios that own their transverter setup (Kenwood HF, Flex SmartSDR)
    /// and for radios with nothing to tune.
    /// </summary>
    public static bool IsSupported(RigType type) =>
        type is not (RigType.None or RigType.Dummy or RigType.FlexSmartSdr)
        && !RigSettings.IsKenwoodHfEndpoint(type);

    /// <summary>LO after ppm and Hz calibration, rounded to whole Hz.</summary>
    public static long ActualLoHz(TransverterSettings transverter)
    {
        var ppm = double.IsFinite(transverter.CalibrationPpm) ? transverter.CalibrationPpm : 0;
        return (long)Math.Round(transverter.LoHz * (1 + ppm * 1e-6)) + transverter.CalibrationHz;
    }

    public static bool IsUsable(TransverterSettings? transverter) =>
        transverter is { Enabled: true, LoHz: > 0, RfMinHz: > 0 }
        && transverter.RfMaxHz >= transverter.RfMinHz
        && ActualLoHz(transverter) > 0;

    public static bool HasUsable(IEnumerable<TransverterSettings>? transverters) =>
        transverters?.Any(IsUsable) == true;

    /// <summary>First enabled converter whose RF range contains <paramref name="rfHz"/>.</summary>
    public static TransverterSettings? Select(IEnumerable<TransverterSettings>? transverters, long rfHz)
    {
        if (transverters is null || rfHz <= 0)
            return null;

        foreach (var transverter in transverters)
        {
            if (IsUsable(transverter) && rfHz >= transverter.RfMinHz && rfHz <= transverter.RfMaxHz)
                return transverter;
        }

        return null;
    }

    /// <summary>Converters that apply to the receive or transmit leg of <paramref name="rig"/>.</summary>
    public static IReadOnlyList<TransverterSettings> ForLeg(RigSettings? rig, bool uplink)
    {
        if (rig is null)
            return [];

        if (rig.DualRadioEnabled)
        {
            var endpoint = uplink ? rig.Uplink : rig.Downlink;
            return endpoint is not null && IsSupported(endpoint.Type) ? endpoint.Transverters ?? [] : [];
        }

        if (!IsSupported(rig.Type) || (uplink && rig.Type == RigType.SdrConsole))
            return [];

        return (uplink ? rig.UplinkTransverters : rig.DownlinkTransverters) ?? [];
    }

    public static TransverterSettings? SelectForLeg(RigSettings? rig, bool uplink, double centerKHz) =>
        Select(ForLeg(rig, uplink), (long)Math.Round(centerKHz * 1000.0));

    /// <summary>RF to IF. A null converter passes the frequency through. False when the IF is not positive.</summary>
    public static bool TryRfToIf(TransverterSettings? transverter, long rfHz, out long ifHz)
    {
        if (transverter is null)
        {
            ifHz = rfHz;
            return true;
        }

        var lo = ActualLoHz(transverter);
        ifHz = transverter.Side == TransverterLoSide.High ? lo - rfHz : rfHz - lo;
        if (rfHz > 0 && ifHz > 0)
            return true;

        ifHz = 0;
        return false;
    }

    /// <summary>IF to RF. A null converter passes the frequency through.</summary>
    public static long IfToRf(TransverterSettings? transverter, long ifHz)
    {
        if (transverter is null || ifHz <= 0)
            return ifHz;

        var lo = ActualLoHz(transverter);
        return transverter.Side == TransverterLoSide.High ? lo - ifHz : ifHz + lo;
    }

    /// <summary>The frequency the radio tunes for a centre in kHz, for hardware band decisions.</summary>
    public static double ToRadioKHz(TransverterSettings? transverter, double rfKHz) =>
        transverter is not null && TryRfToIf(transverter, (long)Math.Round(rfKHz * 1000.0), out var ifHz)
            ? ifHz / 1000.0
            : rfKHz;

    /// <summary>Mode to send to the radio so the on-air sideband matches <paramref name="mode"/>.</summary>
    public static string ToRadioMode(TransverterSettings? transverter, string mode) =>
        transverter?.Side == TransverterLoSide.High ? SwapSideband(mode) : mode;

    /// <summary>Swap USB and LSB sidebands. FM, CW, DV and anything else are returned unchanged.</summary>
    public static string SwapSideband(string mode) =>
        TransponderCatModes.Normalize(mode) switch
        {
            "USB" => "LSB",
            "LSB" => "USB",
            "DATA-USB" => "DATA-LSB",
            "DATA-LSB" => "DATA-USB",
            "USB-D" => "LSB-D",
            "LSB-D" => "USB-D",
            "PKTUSB" => "PKTLSB",
            "PKTLSB" => "PKTUSB",
            "DIGU" => "DIGL",
            "DIGL" => "DIGU",
            _ => mode
        };

    /// <summary>Whether the selected radio can tune <paramref name="hz"/> over CAT.</summary>
    public static bool IsTunableByRadio(RigType type, long hz)
    {
        if (hz <= 0)
            return false;

        var hf = hz is >= 1_800_000 and <= 54_000_000;
        var vhf = hz is >= 144_000_000 and <= 148_000_000;
        var uhf = hz is >= 430_000_000 and <= 450_000_000;
        var lBand = hz is >= 1_200_000_000 and <= 1_300_000_000;

        return type switch
        {
            RigType.IcomIc7300 => hf,
            RigType.IcomIc706 or RigType.IcomIc706Mkii => hf || vhf,
            RigType.IcomIc706MkiiG or RigType.IcomIc7100 or RigType.IcomIc705 => hf || vhf || uhf,
            RigType.IcomIc820 or RigType.IcomIc821h or RigType.IcomId5200 => vhf || uhf,
            RigType.IcomIc910 or RigType.IcomIc9700 => vhf || uhf || lBand,
            RigType.IcomIc9100 => hf || vhf || uhf || lBand,
            RigType.IcomIc905 => !hf && IcomCivCodec.IsValidSatelliteFrequencyHz(hz),
            RigType.YaesuFt817 or RigType.YaesuFt818 or RigType.YaesuFt857 or RigType.YaesuFt847 =>
                hz is >= 100_000 and <= 470_000_000,
            RigType.YaesuFt991 or RigType.YaesuFt991a or RigType.YaesuFtx1 =>
                hz is >= YaesuFt991CatCodec.MinFrequencyHz and <= YaesuFt991CatCodec.MaxFrequencyHz,
            RigType.KenwoodTs2000 or RigType.KenwoodTs790 => hz is >= 100_000 and <= 1_300_000_000,
            RigType.KenwoodThD74 or RigType.KenwoodThD75 => hz is >= 100_000 and <= 524_000_000,
            RigType.SdrConsole => hz is >= 100_000 and <= 99_999_999_999,
            _ => true
        };
    }

    /// <summary>Stable text for the usable converters, empty when there are none.</summary>
    public static string Signature(IEnumerable<TransverterSettings>? transverters)
    {
        if (transverters is null)
            return "";

        return string.Join(";", transverters.Where(IsUsable).Select(t => string.Create(
            CultureInfo.InvariantCulture,
            $"{t.Name},{t.LoHz},{t.Side},{t.RfMinHz},{t.RfMaxHz},{t.CalibrationPpm:R},{t.CalibrationHz}")));
    }

    public static string FormatMHz(long hz) =>
        (hz / 1_000_000m).ToString("0.000###", CultureInfo.InvariantCulture);
}

/// <summary>A common converter setup offered in Settings.</summary>
public sealed record TransverterPreset(
    string Name, long LoHz, TransverterLoSide Side, long RfMinHz, long RfMaxHz, long ExampleHz)
{
    private static long Hz(double mhz) => (long)Math.Round(mhz * 1_000_000);

    private static TransverterPreset Low(string name, long loMHz, double minMHz, double maxMHz, double? exampleMHz = null) =>
        new(name, loMHz * 1_000_000, TransverterLoSide.Low, Hz(minMHz), Hz(maxMHz),
            Hz(exampleMHz ?? (minMHz + maxMHz) / 2));

    public static readonly IReadOnlyList<TransverterPreset> All =
    [
        Low("QO-100 LNB 9750 MHz", 9750, 10489.5, 10500, 10489.745),
        Low("QO-100 LNB 10000 MHz", 10000, 10489.5, 10500, 10489.745),
        Low("QO-100 2.4 GHz, 144 MHz IF", 2256, 2400, 2410, 2400.245),
        Low("QO-100 2.4 GHz, 432 MHz IF", 1968, 2400, 2410, 2400.245),
        Low("2 m, 28 MHz IF", 116, 144, 148),
        Low("70 cm, 28 MHz IF", 404, 432, 436),
        Low("23 cm, 144 MHz IF", 1152, 1296, 1300),
        Low("23 cm, 28 MHz IF", 1268, 1296, 1300),
        Low("13 cm, 144 MHz IF", 2160, 2304, 2308),
        Low("6 cm, 144 MHz IF", 5616, 5760, 5764),
        Low("3 cm, 144 MHz IF", 10224, 10368, 10372)
    ];

    public bool Matches(TransverterSettings t) =>
        t.LoHz == LoHz && t.Side == Side && t.RfMinHz == RfMinHz && t.RfMaxHz == RfMaxHz;
}
