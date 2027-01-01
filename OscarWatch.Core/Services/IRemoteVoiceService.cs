using OscarWatch.Core.Models;
using OscarWatch.Core.RemoteLink;

namespace OscarWatch.Core.Services;

/// <summary>Command outcome for remote voice, mapped onto Remote Link error codes.</summary>
public readonly record struct RemoteVoiceCommandResult(bool Success, string? Code = null, string? Message = null)
{
    public static RemoteVoiceCommandResult Ok() => new(true);

    public static RemoteVoiceCommandResult Fail(string code, string message) => new(false, code, message);
}

/// <summary>Shack radio audio and PTT for Remote Link voice, and Settings tests.</summary>
public interface IRemoteVoiceService
{
    event Action? StateChanged;

    bool IsKeyed { get; }

    double RxPeak { get; }

    double TxPeak { get; }

    bool InputReady { get; }

    bool OutputReady { get; }

    IReadOnlyList<AudioInputDevice> GetInputDevices();

    IReadOnlyList<AudioInputDevice> GetOutputDevices();

    void AttachStationContext(Func<RemoteVoiceStationSnapshot> readStation);

    void ApplySettings();

    RemoteVoiceState ReadState(bool youAreController, bool listening);

    RemoteVoiceCommandResult StartListen();

    RemoteVoiceCommandResult StopListen();

    RemoteVoiceCommandResult SetVoicePtt(bool keyed);

    RemoteVoiceCommandResult SetVoiceRxGain(double gain);

    RemoteVoiceCommandResult SetVoiceTxLevel(double level);

    void Halt();

    bool TryAcceptTxFrame(RemoteVoiceAudioFrame frame);

    event Action<byte[]>? RxFrameReady;

    Task TestReceiveAsync(CancellationToken cancellationToken = default);

    Task TestTransmitAsync(bool keyRadio, CancellationToken cancellationToken = default);

    void StopTests();

    void RefreshWatchdog();
}
