using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;

namespace OscarWatch.Rig;

/// <summary>
/// SDR Console's Kenwood subset (https://www.sdr-radio.com/SerialPort).
/// FA is receiver 1. FB is another receiver, never an independent transmit VFO.
/// </summary>
public sealed class SdrConsoleDriver : IRigDriver
{
    private readonly IKenwoodCatTransport _transport;
    private readonly int _catDelayMs;
    private bool _receiverSelected = true;

    public SdrConsoleDriver(string port, int baudRate, int catDelayMs = 50)
        : this(new KenwoodCatTransport(port, baudRate, hardwareRtsEnabled: false), catDelayMs)
    {
    }

    internal SdrConsoleDriver(IKenwoodCatTransport transport, int catDelayMs = 50)
    {
        _transport = transport;
        _catDelayMs = catDelayMs;
    }

    public RigType RigType => RigType.SdrConsole;
    public bool IsConnected => _transport.IsOpen;
    public bool SupportsTracking => true;
    public bool SupportsVfoExchange => false;

    public void Open() => _transport.Open();
    public void Dispose() => _transport.Dispose();

    public bool TryConfirmIdentity() => ReadFrequencyHz(RigVfo.Main) is not null;

    public long? ReadFrequencyHz(RigVfo vfo)
    {
        if (!IsConnected || vfo is not (RigVfo.Main or RigVfo.VfoA))
            return null;

        // Require a complete receiver 1 reply, including all eleven digits at 10 GHz.
        var reply = _transport.Transact("FA;", _catDelayMs);
        return reply is { Length: KenwoodCatCodec.FrequencyDigits + 3 }
            && reply.StartsWith("FA", StringComparison.Ordinal) && reply[^1] == ';'
            && KenwoodCatCodec.TryParseFrequencyHz(reply, out var hz) && hz >= 100_000
            ? hz : null;
    }

    public void SelectVfo(RigVfo vfo, bool force = false) =>
        _receiverSelected = vfo is RigVfo.Main or RigVfo.VfoA;

    public bool SetFrequencyHz(long hz) =>
        IsConnected && _receiverSelected && hz is >= 100_000 and <= 99_999_999_999
        && _transport.SendFireAndForget(KenwoodCatCodec.BuildSetFrequencyCommand('A', hz), _catDelayMs);

    public void SetMode(string mode)
    {
        if (!IsConnected || !_receiverSelected)
            return;

        // MD addresses the active receiver, unlike FA which always addresses receiver 1.
        if (!KenwoodCatCodec.TryGetModeCode(mode, out var code))
        {
            if (!string.Equals(mode, "CWR", StringComparison.OrdinalIgnoreCase))
                return;
            code = '7';
        }

        if (_transport.Transact("FR;", _catDelayMs) == "FR0;")
            _transport.SendFireAndForget(KenwoodCatCodec.BuildSetModeCommand(code), _catDelayMs);
    }

    public void SetSplitOn(bool on) { }
    public void SetSatelliteMode(bool on) { }
    public void ExchangeVfos() { }
    public void SetToneOn(bool on) { }
    public void SetToneSquelchOn(bool on) { }
    public void SetToneHz(double hz, bool squelchTone) { }
}
