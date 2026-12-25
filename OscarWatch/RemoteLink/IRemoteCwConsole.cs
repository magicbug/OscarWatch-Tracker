using OscarWatch.Core.RemoteLink;

namespace OscarWatch.RemoteLink;

/// <summary>
/// Narrow adapter between Remote Link and OscarWatch CW.
/// Implementations must not expose sockets.
/// </summary>
public interface IRemoteCwConsole
{
    void HoldRemoteSession();

    void ReleaseRemoteSession(bool haltRemoteTransmit);

    RemoteLinkCwState ReadState();

    IReadOnlyList<RemoteLinkCwCopyLine> ReadCopy();

    bool TryReadSpectrum(Span<float> binsDb);

    RemoteLinkResult Start();

    RemoteLinkResult Stop();

    RemoteLinkResult Clear();

    RemoteLinkResult Tune(double hz);

    RemoteLinkResult ResetTune();

    RemoteLinkResult SendMacro(int index);

    RemoteLinkResult SendText(string text);

    RemoteLinkResult StopSend();

    RemoteLinkResult Align();

    RemoteLinkResult UndoAlign();

    RemoteLinkResult SetWpm(int wpm);

    RemoteLinkResult Fill(string? call, string? grid);

    Task<RemoteLinkResult> LogAsync();

    RemoteLinkResult Halt();
}
