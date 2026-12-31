using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;
using Serilog;

namespace OscarWatch.Rig;

/// <summary>
/// Yaesu FT-991 / FT-991A CAT driver for one dual-radio leg, or for both legs of a single radio in split.
/// Downlink uses VFO-A; uplink may use split with TX on VFO-B for Doppler during keydown.
/// </summary>
public class YaesuFt991Driver : IRigDriver
{
    private static readonly ILogger Log = Serilog.Log.ForContext<YaesuFt991Driver>();

    private readonly IYaesuNewCatTransport _transport;
    private readonly RigType _rigType;
    private readonly int _catDelayMs;
    private RigVfo _currentVfo = RigVfo.Main;
    private bool _splitOn;
    private bool _independentVfos;
    private int? _lastCtcssIndex;
    private long _lastMainHz;
    private long _lastSubHz;
    private long _lastVfoAHz;
    private long _lastVfoBHz;
    private bool _outOfRangeWarned;

    public YaesuFt991Driver(
        RigType rigType,
        string port,
        int baudRate,
        RigRegion region = RigRegion.EU,
        int catDelayMs = 50)
        : this(rigType, new YaesuNewCatTransport(port, baudRate), region, catDelayMs)
    {
    }

    internal YaesuFt991Driver(
        RigType rigType,
        IYaesuNewCatTransport transport,
        RigRegion region = RigRegion.EU,
        int catDelayMs = 50)
    {
        if (!RigSettings.IsYaesuNewCatDualEndpoint(rigType))
            throw new ArgumentOutOfRangeException(nameof(rigType));

        _rigType = rigType;
        _transport = transport;
        _catDelayMs = catDelayMs;
    }

    public RigType RigType => _rigType;

    /// <summary>DTR only: RTS on this port is hardware flow control.</summary>
    public bool TrySetHandshakeLine(bool useRts, bool assert) =>
        !useRts && _transport.IsOpen && _transport.TrySetDtr(assert);

    public bool TryConfirmIdentity()
    {
        if (!_transport.IsOpen)
            return false;

        var reply = _transport.Transact(YaesuFt991CatCodec.BuildReadFrequencyCommand(vfoB: false), _catDelayMs);
        return YaesuFt991CatCodec.TryParseFrequencyHz(reply ?? "", out var hz)
            && hz is >= YaesuFt991CatCodec.MinFrequencyHz and <= YaesuFt991CatCodec.MaxFrequencyHz;
    }
    public bool IsConnected => _transport.IsOpen;
    public bool SupportsTracking => true;
    public bool SupportsVfoExchange => false;
    public bool SupportsCatPtt => true;

    public void SetPtt(bool transmit)
    {
        if (!_transport.IsOpen)
            return;

        _transport.SendCommand(YaesuFt991CatCodec.BuildPttCommand(transmit), _catDelayMs);
    }
    public bool SupportsRfPowerRead => true;

    public void Open()
    {
        _transport.Open();
        SetDialLock(false);
    }

    public bool TryReadRfPowerWatts(out double watts)
    {
        watts = 0;
        if (!_transport.IsOpen)
            return false;

        var reply = _transport.Transact(YaesuFt991CatCodec.BuildReadPowerCommand(), _catDelayMs);
        if (reply is null || !YaesuFt991CatCodec.TryParsePowerWatts(reply, out var value))
            return false;

        watts = value;
        return true;
    }

    public bool SupportsRfPowerWrite => true;

    public bool TrySetRfPowerWatts(double watts)
    {
        if (!_transport.IsOpen || !YaesuFt991CatCodec.TryBuildSetPowerCommand(watts, out var command))
            return false;

        return _transport.SendCommand(command, _catDelayMs);
    }

    public long? ReadFrequencyHz(RigVfo vfo)
    {
        var cached = CachedFrequencyHz(vfo);
        if (!_transport.IsOpen)
            return cached > 0 ? cached : null;

        var reply = _transport.Transact(YaesuFt991CatCodec.BuildReadFrequencyCommand(UseVfoB(vfo)), _catDelayMs);
        if (reply is null)
            return cached > 0 ? cached : null;

        if (!YaesuFt991CatCodec.TryParseFrequencyHz(reply, out var hz) || hz <= 0)
            return cached > 0 ? cached : null;

        StoreFrequencyHz(vfo, hz);
        return hz;
    }

    public bool SetFrequencyHz(long hz)
    {
        // Reject before caching or sending so a bad computed value never becomes the "last" frequency.
        if (hz < YaesuFt991CatCodec.MinFrequencyHz || hz > YaesuFt991CatCodec.MaxFrequencyHz)
        {
            WarnOutOfRangeOnce(hz);
            return false;
        }

        _outOfRangeWarned = false;
        StoreFrequencyHz(_currentVfo, hz);
        if (!_transport.IsOpen)
            return true;

        try
        {
            var vfoB = UseVfoB(_currentVfo);
            var cmd = YaesuFt991CatCodec.BuildSetFrequencyCommand(vfoB, hz);
            if (!_transport.SendCommand(cmd, _catDelayMs))
                return false;

            // A dual-radio uplink leg mirrors A to B. In a single-radio pass B holds the uplink.
            if (_splitOn && !_independentVfos && !vfoB)
                _transport.SendCommand(YaesuFt991CatCodec.BuildCopyVfoAToBCommand(), _catDelayMs);

            return true;
        }
        catch (ArgumentOutOfRangeException ex)
        {
            Log.Warning(ex, "{RigType} frequency {Hz} out of CAT range", _rigType, hz);
            return false;
        }
    }

    /// <summary>
    /// Tracking retries every tick, so a persistent bad value would otherwise log on every write.
    /// The first rejection in a run is logged at warning level, and repeats drop to debug.
    /// </summary>
    private void WarnOutOfRangeOnce(long hz)
    {
        if (_outOfRangeWarned)
        {
            Log.Debug("{RigType} frequency {Hz} Hz still outside CAT range; not sent", _rigType, hz);
            return;
        }

        _outOfRangeWarned = true;
        Log.Warning(
            "{RigType} frequency {Hz} Hz is outside CAT range {MinHz}-{MaxHz} Hz; not sent",
            _rigType,
            hz,
            YaesuFt991CatCodec.MinFrequencyHz,
            YaesuFt991CatCodec.MaxFrequencyHz);
    }

    public void SelectVfo(RigVfo vfo, bool force = false)
    {
        if (!force && _currentVfo == vfo)
            return;

        _currentVfo = vfo;
    }

    public void SetMode(string mode)
    {
        if (!_transport.IsOpen)
            return;

        if (!YaesuFt991CatCodec.TryGetModeCode(mode, out var code))
        {
            Log.Warning("{RigType} unsupported mode {Mode}", _rigType, mode);
            return;
        }

        _transport.SendCommand(YaesuFt991CatCodec.BuildSetModeCommand(code), _catDelayMs);
        SetDialLock(YaesuFt991CatCodec.IsFmMode(mode));
    }

    public void SetSatelliteMode(bool on)
    {
    }

    public void SetSplitOn(bool on)
    {
        _splitOn = on;
        _independentVfos = false;
        if (!_transport.IsOpen)
            return;

        _transport.SendCommand(YaesuFt991CatCodec.BuildSetTxVfoCommand(on), _catDelayMs);
    }

    /// <summary>True while VFO-A holds the downlink and VFO-B holds the uplink of the same pass.</summary>
    public bool IsSplitPassActive => _independentVfos;

    /// <summary>True only when the radio answers that it is transmitting.</summary>
    public bool IsTransmitting() =>
        _transport.IsOpen
        && YaesuFt991CatCodec.TryParseTransmitState(
            _transport.Transact(YaesuFt991CatCodec.BuildReadTransmitStateCommand(), _catDelayMs),
            out var transmitting)
        && transmitting;

    /// <summary>
    /// Put the downlink on VFO-A and the uplink on VFO-B, with TX on B.
    /// Mode and CTCSS commands always act on VFO-A, so the uplink is built there, copied to B,
    /// and then VFO-A is set up for the downlink. Afterwards only FA and FB are needed for Doppler.
    /// </summary>
    /// <param name="uplinkCtcssHz">Encode-only tone for an FM uplink, or null for none.</param>
    public (bool RxWritten, bool TxWritten) ProgramSplitPass(
        long rxHz,
        string rxMode,
        long txHz,
        string txMode,
        double? uplinkCtcssHz)
    {
        SelectVfo(RigVfo.VfoA, force: true);
        _splitOn = true;
        _independentVfos = true;

        // Frequency first: a band change on VFO-A recalls the mode last used on that band.
        var uplinkOnA = SetFrequencyHz(txHz);
        var txWritten = false;
        if (uplinkOnA)
        {
            SetMode(txMode);
            if (YaesuFt991CatCodec.IsFmMode(txMode))
            {
                // Automatic repeater shift would move the uplink away from the frequency set here.
                Send(YaesuFt991CatCodec.BuildSimplexShiftCommand());
                if (uplinkCtcssHz is { } hz and > 0)
                    SetToneHz(hz, squelchTone: false);
                else
                    SetToneOn(false);
            }

            if (Send(YaesuFt991CatCodec.BuildCopyVfoAToBCommand()))
            {
                SelectVfo(RigVfo.VfoB, force: true);
                txWritten = SetFrequencyHz(txHz);
            }
        }

        SelectVfo(RigVfo.VfoA, force: true);
        var rxWritten = SetFrequencyHz(rxHz);
        SetMode(rxMode);
        if (YaesuFt991CatCodec.IsFmMode(rxMode))
            SetToneOn(false);

        Send(YaesuFt991CatCodec.BuildSetTxVfoCommand(txOnVfoB: true));
        return (rxWritten, txWritten);
    }

    public void ExchangeVfos()
    {
    }

    public void SetToneOn(bool on)
    {
        if (!_transport.IsOpen)
            return;

        if (!on)
        {
            _transport.SendCommand(YaesuFt991CatCodec.BuildCtcssOffCommand(), _catDelayMs);
            return;
        }

        if (_lastCtcssIndex is not { } index)
            return;

        _transport.SendCommand(YaesuFt991CatCodec.BuildCtcssEncodeCommand(index), _catDelayMs);
    }

    public void SetToneSquelchOn(bool on)
    {
        if (!_transport.IsOpen)
            return;

        if (!on)
        {
            _transport.SendCommand(YaesuFt991CatCodec.BuildCtcssOffCommand(), _catDelayMs);
            return;
        }

        if (_lastCtcssIndex is not { } index)
            return;

        _transport.SendCommand(YaesuFt991CatCodec.BuildCtcssSquelchCommand(index), _catDelayMs);
    }

    public void SetToneHz(double hz, bool squelchTone)
    {
        if (!_transport.IsOpen)
            return;

        if (!YaesuFt991CatCodec.TryGetCtcssIndex(hz, out var index))
        {
            Log.Warning("{RigType} does not support CTCSS {Hz} Hz", _rigType, hz);
            return;
        }

        _lastCtcssIndex = index;
        var cmd = squelchTone
            ? YaesuFt991CatCodec.BuildCtcssSquelchCommand(index)
            : YaesuFt991CatCodec.BuildCtcssEncodeCommand(index);
        _transport.SendCommand(cmd, _catDelayMs);
    }

    public void Dispose()
    {
        try
        {
            if (_transport.IsOpen)
                SetDialLock(false);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "{RigType} dial unlock failed", _rigType);
        }

        _transport.Dispose();
    }

    private bool Send(string command) =>
        _transport.IsOpen && _transport.SendCommand(command, _catDelayMs);

    private void SetDialLock(bool on) =>
        _transport.SendCommand(YaesuFt991CatCodec.BuildDialLockCommand(on), _catDelayMs);

    private static bool UseVfoB(RigVfo vfo) =>
        vfo is RigVfo.Sub or RigVfo.VfoB;

    private long CachedFrequencyHz(RigVfo vfo) => vfo switch
    {
        RigVfo.Main => _lastMainHz,
        RigVfo.Sub => _lastSubHz,
        RigVfo.VfoA => _lastVfoAHz,
        RigVfo.VfoB => _lastVfoBHz,
        _ => 0
    };

    private void StoreFrequencyHz(RigVfo vfo, long hz)
    {
        switch (vfo)
        {
            case RigVfo.Main:
            case RigVfo.VfoA:
                _lastMainHz = hz;
                _lastVfoAHz = hz;
                break;
            case RigVfo.Sub:
            case RigVfo.VfoB:
                _lastSubHz = hz;
                _lastVfoBHz = hz;
                break;
        }
    }
}
