using CommunityToolkit.Mvvm.ComponentModel;
using OscarWatch.Core.CwDecode;
using OscarWatch.Core.Display;
using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;

namespace OscarWatch.ViewModels;

public partial class FrequencyOverlayViewModel
{
    private CorrectedFrequencies? _lastRadioCorrected;

    [ObservableProperty] private bool _showIfRow;
    [ObservableProperty] private string _ifReceiveText = "";
    [ObservableProperty] private string _ifTransmitText = "";
    [ObservableProperty] private string _collapsedIfText = "";

    private TransverterSettings? ActiveTransverter(SatelliteTransponderMode mode, bool uplink)
    {
        var rig = _settings.Current.Rig;
        if (rig is not { Enabled: true })
            return null;

        // A swapped dual-radio pair exchanges the physical radios, and their converters with them.
        var leg = DualRadioLegsSwapped && DualRadioLegSwap.CanSwap(rig) ? !uplink : uplink;
        return TransverterConverter.SelectForLeg(rig, leg, uplink ? mode.UplinkKHz : mode.DownlinkKHz);
    }

    /// <summary>
    /// CW is not swapped behind a high-side LO, so audio pitch moves against RF.
    /// Sideband modes are swapped on the radio and keep their on-air sense.
    /// </summary>
    internal string? EffectiveCwReceiveMode(SatelliteTransponderMode mode, string? receiveMode)
    {
        if (!CwUplinkAlignCalculator.IsCwMode(receiveMode)
            || ActiveTransverter(mode, uplink: false)?.Side != TransverterLoSide.High)
            return receiveMode;

        return CwUplinkAlignCalculator.ResolveReceiveSidebandSign(receiveMode) > 0 ? "CW-R" : "CW";
    }

    private void RefreshIfDisplay() => UpdateIfDisplay(_lastRadioCorrected);

    private void UpdateIfDisplay(CorrectedFrequencies? corrected)
    {
        _lastRadioCorrected = corrected;
        double? rx = null, tx = null;
        if (corrected is { } c && SelectedMode is { } mode)
        {
            rx = IfKHz(ActiveTransverter(mode, false), c.RadioReceiveKHz);
            if (!IsBeaconOnly)
                tx = IfKHz(ActiveTransverter(mode, true), c.RadioTransmitKHz);
        }

        var show = rx is not null || tx is not null;
        IfReceiveText = rx is { } r ? FrequencyDisplayFormat.FormatMHz(r) : "";
        IfTransmitText = tx is { } t ? FrequencyDisplayFormat.FormatMHz(t) : "";
        CollapsedIfText = show
            ? string.Join(" ", new[]
            {
                _l.Get("Freq.If"),
                tx is { } up ? "↑" + FrequencyDisplayFormat.FormatMHzCompact(up) : null,
                rx is { } down ? "↓" + FrequencyDisplayFormat.FormatMHzCompact(down) : null
            }.OfType<string>())
            : "";

        if (ShowIfRow != show)
        {
            ShowIfRow = show;
            RequestOverlayReclamp();
        }
    }

    private static double? IfKHz(TransverterSettings? converter, double rfKHz) =>
        converter is not null
        && TransverterConverter.TryRfToIf(converter, (long)Math.Round(rfKHz * 1000.0), out var hz)
            ? hz / 1000.0
            : null;
}
