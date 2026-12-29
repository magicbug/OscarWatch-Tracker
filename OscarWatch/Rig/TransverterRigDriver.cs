using OscarWatch.Core.Cw;
using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;
using Serilog;

namespace OscarWatch.Rig;

/// <summary>Reaches the real driver behind a <see cref="TransverterRigDriver"/>.</summary>
public static class RigDriverUnwrap
{
    /// <summary>
    /// The hardware driver. Frequencies and modes exchanged with it are in the radio's own (IF) terms.
    /// </summary>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(driver))]
    public static IRigDriver? Inner(IRigDriver? driver) =>
        driver is TransverterRigDriver wrapper ? wrapper.Inner : driver;
}

/// <summary>
/// Speaks on-air RF to <see cref="RigController"/> and IF to the radio behind an external converter.
/// </summary>
public sealed class TransverterRigDriver : IRigDriver
{
    private static readonly ILogger Log = Serilog.Log.ForContext<TransverterRigDriver>();

    private readonly RigType _configuredType;
    private readonly Leg _receive;
    private readonly Leg _transmit;
    private RigVfo _receiveVfo = RigVfo.Main;
    private RigVfo _currentVfo = RigVfo.Main;
    private bool _sharedVfoOnTransmit;

    private TransverterRigDriver(
        IRigDriver inner,
        RigType configuredType,
        IEnumerable<TransverterSettings> receive,
        IEnumerable<TransverterSettings>? transmit)
    {
        Inner = inner;
        _configuredType = configuredType;
        _receive = new Leg(receive);
        _transmit = transmit is null ? _receive : new Leg(transmit);
    }

    public IRigDriver Inner { get; }

    public static IRigDriver Wrap(IRigDriver driver, RigSettings settings)
    {
        if (driver is TransverterRigDriver || settings.DualRadioEnabled)
            return driver;

        var receive = TransverterConverter.ForLeg(settings, uplink: false);
        var transmit = TransverterConverter.ForLeg(settings, uplink: true);
        return TransverterConverter.HasUsable(receive) || TransverterConverter.HasUsable(transmit)
            ? new TransverterRigDriver(driver, settings.Type, receive, transmit)
            : driver;
    }

    public static IRigDriver Wrap(IRigDriver driver, RigEndpointSettings endpoint) =>
        driver is not TransverterRigDriver
        && TransverterConverter.IsSupported(endpoint.Type)
        && TransverterConverter.HasUsable(endpoint.Transverters)
            ? new TransverterRigDriver(driver, endpoint.Type, endpoint.Transverters, null)
            : driver;

    /// <summary>
    /// Choose each leg's converter from the nominal centre and hold it for the pass, so Doppler
    /// or an offset at the edge of the range cannot switch the radio back to raw RF.
    /// </summary>
    public void BeginPass(long receiveCenterHz, long transmitCenterHz)
    {
        _sharedVfoOnTransmit = false;
        _receive.Latch(ReferenceEquals(_receive, _transmit) && receiveCenterHz <= 0 ? transmitCenterHz : receiveCenterHz);
        if (!ReferenceEquals(_receive, _transmit))
            _transmit.Latch(transmitCenterHz);
    }

    public void SetReceiveVfo(RigVfo vfo) => _receiveVfo = vfo;

    /// <summary>For radios that carry both legs on one VFO (IC-820 / IC-821H same-band hold).</summary>
    public void SetSharedVfoTransmit(bool transmit) => _sharedVfoOnTransmit = transmit;

    public TransverterSettings? Active(bool uplink) => (uplink ? _transmit : _receive).Active;

    public bool TryToRadioHz(bool uplink, long rfHz, out long radioHz)
    {
        var leg = uplink ? _transmit : _receive;
        var converter = leg.For(rfHz);
        if (!TransverterConverter.TryRfToIf(converter, rfHz, out radioHz))
        {
            Log.Warning("Transverter {Name} cannot convert {RfHz} Hz to an IF", converter?.Name, rfHz);
            return false;
        }

        return converter is null || TransverterConverter.IsTunableByRadio(_configuredType, radioHz);
    }

    public string ToRadioMode(bool uplink, string mode) =>
        TransverterConverter.ToRadioMode(Active(uplink), mode);

    private Leg LegFor(RigVfo vfo)
    {
        if (_sharedVfoOnTransmit)
            return _transmit;
        if (vfo == _receiveVfo)
            return _receive;
        return vfo is RigVfo.Sub or RigVfo.VfoB ? _transmit : _receive;
    }

    public bool IsConnected => Inner.IsConnected;
    public RigType RigType => Inner.RigType;
    public bool TryConfirmIdentity() => Inner.TryConfirmIdentity();
    public void Open() => Inner.Open();

    public long? ReadFrequencyHz(RigVfo vfo)
    {
        var read = Inner.ReadFrequencyHz(vfo);
        if (read is not > 0)
            return read;

        var rf = TransverterConverter.IfToRf(LegFor(vfo).Active, read.Value);
        return rf > 0 ? rf : null;
    }

    public bool SetFrequencyHz(long hz) =>
        TryToRadioHz(!ReferenceEquals(LegFor(_currentVfo), _receive), hz, out var radioHz)
        && Inner.SetFrequencyHz(radioHz);

    public void SelectVfo(RigVfo vfo, bool force = false)
    {
        _currentVfo = vfo;
        Inner.SelectVfo(vfo, force);
    }

    public void SetMode(string mode) =>
        Inner.SetMode(TransverterConverter.ToRadioMode(LegFor(_currentVfo).Active, mode));

    public void SetSplitOn(bool on) => Inner.SetSplitOn(on);
    public void SetSatelliteMode(bool on) => Inner.SetSatelliteMode(on);
    public void ExchangeVfos() => Inner.ExchangeVfos();
    public void SetToneOn(bool on) => Inner.SetToneOn(on);
    public void SetToneSquelchOn(bool on) => Inner.SetToneSquelchOn(on);
    public void SetToneHz(double hz, bool squelchTone) => Inner.SetToneHz(hz, squelchTone);
    public bool SupportsTracking => Inner.SupportsTracking;
    public bool IsSatelliteModeActive => Inner.IsSatelliteModeActive;
    public bool SupportsVfoExchange => Inner.SupportsVfoExchange;
    public bool SupportsCatPtt => Inner.SupportsCatPtt;
    public void SetPtt(bool transmit) => Inner.SetPtt(transmit);
    public bool SupportsRfPowerRead => Inner.SupportsRfPowerRead;
    public bool TryReadRfPowerWatts(out double watts) => Inner.TryReadRfPowerWatts(out watts);
    public bool TryReadRfPowerLevel(out int level0To255) => Inner.TryReadRfPowerLevel(out level0To255);
    public bool SupportsRfPowerWrite => Inner.SupportsRfPowerWrite;
    public bool TrySetRfPowerWatts(double watts) => Inner.TrySetRfPowerWatts(watts);
    public bool TrySetRfPowerLevel(int level0To255) => Inner.TrySetRfPowerLevel(level0To255);
    public bool TrySetHandshakeLine(bool useRts, bool assert) => Inner.TrySetHandshakeLine(useRts, assert);
    public bool SupportsCwText => Inner.SupportsCwText;
    public bool TrySendCwText(CwMessage piece) => Inner.TrySendCwText(piece);
    public bool TryStopCwText() => Inner.TryStopCwText();
    public bool TrySetCwSpeed(int wpm) => Inner.TrySetCwSpeed(wpm);
    public void Dispose() => Inner.Dispose();

    private sealed class Leg(IEnumerable<TransverterSettings> converters)
    {
        private readonly List<TransverterSettings> _converters = TransverterSettings.CloneList(converters);
        private bool _latched;

        public TransverterSettings? Active { get; private set; }

        public void Latch(long centerHz)
        {
            Active = TransverterConverter.Select(_converters, centerHz);
            _latched = true;
        }

        public TransverterSettings? For(long rfHz) =>
            _latched ? Active : Active = TransverterConverter.Select(_converters, rfHz);
    }
}
