using OscarWatch.Core.RemoteLink;

namespace OscarWatch.RemoteLink;

/// <summary>Narrow adapter between Remote Link and shack voice audio.</summary>
public interface IRemoteVoiceConsole
{
    RemoteVoiceState ReadState(bool youAreController, bool listening);

    RemoteLinkResult StartListen();

    RemoteLinkResult StopListen();

    RemoteLinkResult SetVoicePtt(bool keyed);

    void Halt();

    bool TryAcceptTxFrame(RemoteVoiceAudioFrame frame);

    event Action<byte[]>? RxFrameReady;

    event Action? StateChanged;

    bool IsKeyed { get; }
}
