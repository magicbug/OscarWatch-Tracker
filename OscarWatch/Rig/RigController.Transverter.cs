using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;

namespace OscarWatch.Rig;

public sealed partial class RigController
{
    /// <summary>Set when a converter's IF cannot be tuned on this pass. Holds CAT until the next pass init.</summary>
    private (string Radio, string IfMHz)? _transverterRangeError;

    private static string WithTransverterKey(string key, IEnumerable<TransverterSettings>? converters)
    {
        var signature = TransverterConverter.Signature(converters);
        return signature.Length == 0 ? key : $"{key}|xvtr:{signature}";
    }

    private static string WithTransverterKey(string key, RigSettings settings) =>
        WithTransverterKey(
            WithTransverterKey(key, TransverterConverter.ForLeg(settings, uplink: false)),
            TransverterConverter.ForLeg(settings, uplink: true));

    private static string WithTransverterKey(string key, RigEndpointSettings endpoint) =>
        TransverterConverter.IsSupported(endpoint.Type) ? WithTransverterKey(key, endpoint.Transverters) : key;

    private static bool UseRadioMainSubLayout(RigSettings settings, RigTrackingContext context) =>
        RigSatModeHelper.UseMainSubLayout(
            TransverterConverter.ToRadioKHz(
                TransverterConverter.SelectForLeg(settings, false, context.Mode.DownlinkKHz), context.Mode.DownlinkKHz),
            TransverterConverter.ToRadioKHz(
                TransverterConverter.SelectForLeg(settings, true, context.Mode.UplinkKHz), context.Mode.UplinkKHz));

    private TransverterSettings? ActiveTransverter(bool uplink) =>
        ((uplink ? TxDriver() : RxDriver()) as TransverterRigDriver)?.Active(uplink);

    /// <summary>Downlink centre as the radio sees it, for hardware band choices.</summary>
    private double RadioDownlinkKHz(RigTrackingContext context) =>
        TransverterConverter.ToRadioKHz(ActiveTransverter(false), context.Mode.DownlinkKHz);

    private double RadioUplinkKHz(RigTrackingContext context) =>
        TransverterConverter.ToRadioKHz(ActiveTransverter(true), context.Mode.UplinkKHz);

    /// <summary>RF to the radio's own frequency. 0 when it cannot be converted.</summary>
    private long ToRadioHz(bool uplink, long rfHz) =>
        (uplink ? TxDriver() : RxDriver()) is TransverterRigDriver wrapper
            ? wrapper.TryToRadioHz(uplink, rfHz, out var radioHz) ? radioHz : 0
            : rfHz;

    private string ToRadioMode(bool uplink, string mode) =>
        TransverterConverter.ToRadioMode(ActiveTransverter(uplink), mode);

    private void SetSharedVfoTransmit(bool transmit) =>
        (_driver as TransverterRigDriver)?.SetSharedVfoTransmit(transmit);

    private bool ShowTransverterRangeError()
    {
        if (_transverterRangeError is not { } error)
            return false;

        _isTracking = false;
        SetRigStatus(RigStatusKind.TransverterIfOutOfRange, error.Radio, error.IfMHz);
        return true;
    }

    /// <summary>Latch the converters for this pass. False when an IF is outside the radio's range.</summary>
    private bool BeginTransverterPass(RigSettings settings, RigTrackingContext context)
    {
        _transverterRangeError = null;
        var rx = RxDriver() as TransverterRigDriver;
        var tx = TxDriver() as TransverterRigDriver;
        if (rx is null && tx is null)
            return true;

        var rxCenter = ToHz(context.Mode.DownlinkKHz);
        var txCenter = _receiveOnlyCat ? 0 : ToHz(context.Mode.UplinkKHz);
        rx?.BeginPass(rxCenter, settings.DualRadioEnabled ? 0 : txCenter);
        if (settings.DualRadioEnabled)
            tx?.BeginPass(0, txCenter);

        var corrected = ComputeDoppler(context);
        var rxOk = CheckTransverterLeg(
            "downlink",
            settings.DualRadioEnabled ? settings.Downlink.Type : settings.Type,
            rx?.Active(false),
            ToHz(corrected.RadioReceiveKHz),
            context.EffectiveDownlinkMode);
        var txOk = _receiveOnlyCat || CheckTransverterLeg(
            "uplink",
            settings.DualRadioEnabled ? settings.Uplink.Type : settings.Type,
            tx?.Active(true),
            ToHz(corrected.RadioTransmitKHz),
            context.EffectiveUplinkMode);
        return rxOk && txOk;
    }

    private bool CheckTransverterLeg(string leg, RigType type, TransverterSettings? converter, long rfHz, string mode)
    {
        if (converter is null || rfHz <= 0)
            return true;

        var converted = TransverterConverter.TryRfToIf(converter, rfHz, out var ifHz);
        var radioMode = TransverterConverter.ToRadioMode(converter, mode);
        Log.Information(
            "Transverter {Leg}: name={Name}, loHz={LoHz}, side={Side}, calPpm={Ppm}, calHz={CalHz}, rfHz={RfHz}, ifHz={IfHz}, mode={Mode}, radioMode={RadioMode}, swapped={Swapped}",
            leg, converter.Name, converter.LoHz, converter.Side, converter.CalibrationPpm, converter.CalibrationHz,
            rfHz, ifHz, mode, radioMode, !string.Equals(mode, radioMode, StringComparison.Ordinal));

        if (converted && TransverterConverter.IsTunableByRadio(type, ifHz))
            return true;

        Log.Warning("Transverter {Leg}: IF {IfHz} Hz is outside the {RigType} range; CAT tracking held", leg, ifHz, type);
        _transverterRangeError ??= (DualRadioLegSwap.Describe(type), TransverterConverter.FormatMHz(ifHz));
        return false;
    }
}
