using Avalonia.Threading;
using OscarWatch.Core.Cw;
using OscarWatch.Core.RemoteLink;
using OscarWatch.Cw;
using OscarWatch.Services;
using OscarWatch.ViewModels;

namespace OscarWatch.RemoteLink;

/// <summary>Adapts OscarWatch CW for Remote Link.</summary>
public sealed class RemoteCwConsole : IRemoteCwConsole
{
    public const int TextMaxLength = 200;

    private readonly CwViewModel _cw;
    private readonly CwKeyerPanelViewModel _keyer;
    private readonly CwReceiverService _receiver;
    private readonly QsoLogbookEntryBridge _logbook;

    public RemoteCwConsole(
        CwViewModel cw,
        CwKeyerPanelViewModel keyer,
        CwReceiverService receiver,
        QsoLogbookEntryBridge logbook)
    {
        _cw = cw;
        _keyer = keyer;
        _receiver = receiver;
        _logbook = logbook;
    }

    public void HoldRemoteSession() => OnUi(() =>
    {
        _cw.HoldRemoteSession();
        return true;
    });

    public void ReleaseRemoteSession(bool haltRemoteTransmit) => OnUi(() =>
    {
        _cw.ReleaseRemoteSession(haltRemoteTransmit);
        return true;
    });

    public RemoteLinkCwState ReadState() => OnUi(ReadStateOnUi);

    public IReadOnlyList<RemoteLinkCwCopyLine> ReadCopy() => OnUi(ReadCopyOnUi);

    public bool TryReadSpectrum(Span<float> binsDb) =>
        _cw.IsRunning && _receiver.TryCopyLatestSpectrum(binsDb);

    public RemoteLinkResult Start() => OnUi(() =>
    {
        if (_cw.IsRunning)
            return RemoteLinkResult.Ok();
        _cw.StartRemoteListen();
        return _cw.IsRunning
            ? RemoteLinkResult.Ok()
            : RemoteLinkResult.Fail(
                RemoteLinkProtocol.Errors.ModemUnavailable,
                string.IsNullOrWhiteSpace(_cw.StatusText) ? "CW could not start." : _cw.StatusText);
    });

    public RemoteLinkResult Stop() => OnUi(() =>
    {
        if (!_cw.TryStopRemoteListen())
        {
            return RemoteLinkResult.Fail(
                RemoteLinkProtocol.Errors.DesktopWindowOpen,
                "The desktop CW window is open.");
        }

        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult Clear() => OnUi(() =>
    {
        _cw.ClearCommand.Execute(null);
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult Tune(double hz) => OnUi(() =>
    {
        if (!_cw.IsRunning)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.ModemStopped, "CW is not listening.");
        if (!double.IsFinite(hz) || hz < CwReceiverService.WaterfallMinHz || hz > CwReceiverService.WaterfallMaxHz)
        {
            return RemoteLinkResult.Fail(
                RemoteLinkProtocol.Errors.InvalidArgument,
                "hz must be from 0 to 2000.");
        }

        _cw.TuneTo(hz);
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult ResetTune() => OnUi(() =>
    {
        if (!_cw.IsRunning)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.ModemStopped, "CW is not listening.");
        _cw.ResetTuning();
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult SendMacro(int index) => OnUi(() =>
    {
        var error = _keyer.SendMacroFromRemote(index);
        return error is null
            ? RemoteLinkResult.Ok()
            : RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, error);
    });

    public RemoteLinkResult SendText(string text) => OnUi(() =>
    {
        var body = text ?? "";
        if (body.Length == 0)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "text is required.");
        if (body.Length > TextMaxLength)
        {
            return RemoteLinkResult.Fail(
                RemoteLinkProtocol.Errors.InvalidArgument,
                "The message must be 200 characters or fewer.");
        }

        var error = _keyer.TypeFromRemote(body);
        return error is null
            ? RemoteLinkResult.Ok()
            : RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, error);
    });

    public RemoteLinkResult StopSend() => OnUi(() =>
    {
        _keyer.HaltFromRemote();
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult Align() => OnUi(() =>
    {
        var error = _keyer.AlignFromRemote();
        return error is null
            ? RemoteLinkResult.Ok()
            : RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, error);
    });

    public RemoteLinkResult UndoAlign() => OnUi(() =>
    {
        var error = _keyer.UndoAlignFromRemote();
        return error is null
            ? RemoteLinkResult.Ok()
            : RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Unavailable, error);
    });

    public RemoteLinkResult SetWpm(int wpm) => OnUi(() =>
    {
        if (wpm < CwKeyerSettings.MinWpm || wpm > CwKeyerSettings.MaxWpm)
        {
            return RemoteLinkResult.Fail(
                RemoteLinkProtocol.Errors.InvalidArgument,
                "wpm must be from 5 to 60.");
        }

        _keyer.SetWpmFromRemote(wpm);
        return RemoteLinkResult.Ok();
    });

    public RemoteLinkResult Fill(string? call, string? grid) => OnUi(() =>
    {
        var theirCall = string.IsNullOrWhiteSpace(call) ? null : call.Trim();
        var theirGrid = string.IsNullOrWhiteSpace(grid) ? null : grid.Trim();
        if (theirCall is null && theirGrid is null)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.InvalidArgument, "call or grid is required.");

        var result = _logbook.Fill(theirCall, theirGrid);
        return result == QsoLogbookFillResult.BusyEditing
            ? RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.Busy, "The logbook is editing a saved contact.")
            : RemoteLinkResult.Ok();
    });

    public async Task<RemoteLinkResult> LogAsync()
    {
        var entry = OnUi(() => _logbook.KeyerEntry);
        if (entry is null || !entry.CanCommitQso)
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.LogFailed, "The contact is not ready to log.");

        var call = OnUi(() => entry.BuildCwMacroContext().Call.Trim());
        if (Dispatcher.UIThread.CheckAccess())
        {
            await entry.CommitQsoFromCwAsync().ConfigureAwait(true);
        }
        else
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    await entry.CommitQsoFromCwAsync().ConfigureAwait(true);
                    done.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    done.TrySetException(ex);
                }
            });
            await done.Task.ConfigureAwait(false);
        }
        if (call.Length == 0 || OnUi(() => entry.CanCommitQso))
            return RemoteLinkResult.Fail(RemoteLinkProtocol.Errors.LogFailed, "The contact was not logged.");
        return new RemoteLinkResult(true, LoggedCall: call);
    }

    public RemoteLinkResult Halt() => StopSend();

    private RemoteLinkCwState ReadStateOnUi()
    {
        var entry = _logbook.Attached;
        var macros = new List<RemoteLinkCwMacro>(_keyer.CwButtons.Count);
        foreach (var button in _keyer.CwButtons)
        {
            macros.Add(new RemoteLinkCwMacro
            {
                Index = button.Slot,
                Label = button.Label ?? "",
                Text = button.Template ?? ""
            });
        }

        double? tone = double.IsFinite(_cw.ToneHz) ? _cw.ToneHz : null;

        return new RemoteLinkCwState
        {
            Running = _cw.IsRunning,
            DesktopWindowOpen = _cw.DesktopWindowOpen,
            Status = _cw.StatusText ?? "",
            PendingText = _cw.PendingText ?? "",
            InputLevel = Math.Clamp(_cw.InputLevelPercent / 100.0, 0, 1),
            ToneHz = tone,
            ToneOutOfBand = _cw.ToneOutOfBand,
            SpeedWpm = _cw.SpeedWpm,
            DopplerText = _cw.DopplerText ?? "",
            BandOffsetHz = _cw.BandOffsetHz,
            WaterfallAvailable = _cw.IsRunning,
            KeyerEnabled = _cw.KeyerEnabled,
            KeyerVisible = _keyer.ShowCwKeyer,
            Wpm = (int)(_keyer.CwWpm ?? CwKeyerSettings.DefaultWpm),
            Sending = _keyer.CwSending || _keyer.IsAligning,
            Aligning = _keyer.IsAligning,
            CanAlign = _keyer.AlignEnabled,
            CanUndoAlign = _keyer.CanUndoAlign,
            AlignStatus = _keyer.AlignButtonToolTip ?? "",
            TheirCall = entry?.Call ?? "",
            TheirGrid = entry?.Grid ?? "",
            CanLog = entry?.CanCommitQso == true,
            Macros = macros
        };
    }

    private IReadOnlyList<RemoteLinkCwCopyLine> ReadCopyOnUi()
    {
        var lines = new List<RemoteLinkCwCopyLine>(_cw.Copy.Lines.Count);
        foreach (var line in _cw.Copy.Lines)
        {
            var words = new List<RemoteLinkCwCopyWord>(line.Words.Count);
            foreach (var word in line.Words)
            {
                var item = new RemoteLinkCwCopyWord
                {
                    Text = word.Text,
                    Highlight = HighlightName(word.Highlight)
                };
                if (word is CwCopyLink link)
                {
                    item.Link = link.IsCallsign ? "call" : "grid";
                    item.Value = link.Value;
                }

                words.Add(item);
            }

            lines.Add(new RemoteLinkCwCopyLine
            {
                Stamp = line.Stamp,
                Words = words
            });
        }

        return lines;
    }

    private static string HighlightName(CwCopyHighlight highlight) => highlight switch
    {
        CwCopyHighlight.NewCall => "newCall",
        CwCopyHighlight.WorkedCall => "workedCall",
        CwCopyHighlight.NewGrid => "newGrid",
        CwCopyHighlight.WorkedGrid => "workedGrid",
        CwCopyHighlight.You => "you",
        _ => "none"
    };

    private static T OnUi<T>(Func<T> work)
    {
        if (Dispatcher.UIThread.CheckAccess())
            return work();
        return Dispatcher.UIThread.Invoke(work);
    }
}
