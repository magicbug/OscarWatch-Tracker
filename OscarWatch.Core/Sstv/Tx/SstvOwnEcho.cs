namespace OscarWatch.Core.Sstv.Tx;

/// <summary>Recognises the downlink copy of the picture this station is sending.</summary>
public sealed class SstvOwnEcho
{
    /// <summary>How long after unkeying a picture may still be picked up as our own.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(10);

    private readonly object _gate = new();
    private SstvModeId[]? _mode;
    private DateTime? _endedUtc;

    public void Begin(SstvModeId mode)
    {
        lock (_gate)
        {
            _mode = [mode];
            _endedUtc = null;
        }
    }

    public void End(DateTime utc)
    {
        lock (_gate)
            _endedUtc ??= utc;
    }

    /// <summary>The mode being sent, or just sent, so the decoder expects it.</summary>
    public IReadOnlyCollection<SstvModeId>? Expected(DateTime utc)
    {
        lock (_gate)
            return _mode is not null && (_endedUtc is not { } end || utc - end <= Grace) ? _mode : null;
    }

    public bool Matches(SstvModeId mode, DateTime utc) => Expected(utc)?.Contains(mode) == true;
}
