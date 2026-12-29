using OscarWatch.Core.Hardware;
using OscarWatch.Core.Models;

namespace OscarWatch.Core.Sstv.Tx;

/// <summary>Why SSTV cannot transmit now, or why a transmission was stopped.</summary>
public enum SstvTxBlock
{
    None,
    AlreadyTransmitting,
    NoCallsign,
    Standby,
    NoSatellite,
    NoUplink,
    UnsupportedUplinkMode,
    BelowHorizon,
    RigDisabled,
    DummyUplink,
    SdrConsole,
    RigDisconnected,
    OneWayCat,
    CatPttUnsupported,
    NoPttPort,
    PttPortConflict,
    OtherTransmitter,
    SatelliteChanged,
    UplinkHoldFailed,
}

/// <summary>Everything the transmit gate looks at, sampled at one moment.</summary>
public sealed record SstvTxStation
{
    public string? NoradId { get; init; }
    public string SatelliteName { get; init; } = "";
    public string Transponder { get; init; } = "";
    public string UplinkMode { get; init; } = "";
    public long UplinkHz { get; init; }
    public long DownlinkHz { get; init; }
    public bool IsMoon { get; init; }
    public bool IsStandby { get; init; }
    public double? ElevationDeg { get; init; }
    public string Callsign { get; init; } = "";

    public bool RigEnabled { get; init; }
    public RigType UplinkRig { get; init; }
    public bool RigConnected { get; init; }
    public bool OneWayUplink { get; init; }
    public bool SdrConsoleStandalone { get; init; }
    public bool UplinkSupportsCatPtt { get; init; }
    public bool OtherTransmitterBusy { get; init; }
    public bool PttPortConflict { get; init; }
}

/// <summary>SSTV is only sent through a focused satellite with a real uplink.</summary>
public static class SstvTxGate
{
    public static readonly TimeSpan MaxTransmission = TimeSpan.FromMinutes(6);
    public static readonly TimeSpan WatchdogMargin = TimeSpan.FromSeconds(10);

    public static SstvTxBlock Check(SstvTxStation s, PttOptions ptt, bool blockBelowHorizon)
    {
        if (s.IsStandby)
            return SstvTxBlock.Standby;
        if (s.IsMoon || string.IsNullOrWhiteSpace(s.NoradId) || string.IsNullOrWhiteSpace(s.SatelliteName))
            return SstvTxBlock.NoSatellite;
        if (s.UplinkHz <= 0)
            return SstvTxBlock.NoUplink;
        if (!CarriesAudio(s.UplinkMode))
            return SstvTxBlock.UnsupportedUplinkMode;
        if (blockBelowHorizon && (s.ElevationDeg is not { } el || !double.IsFinite(el) || el < 0))
            return SstvTxBlock.BelowHorizon;
        if (!s.RigEnabled)
            return SstvTxBlock.RigDisabled;
        if (s.UplinkRig == RigType.Dummy)
            return SstvTxBlock.DummyUplink;
        if (s.SdrConsoleStandalone || s.UplinkRig == RigType.SdrConsole)
            return SstvTxBlock.SdrConsole;
        if (!s.RigConnected)
            return SstvTxBlock.RigDisconnected;

        switch (ptt.Method)
        {
            case PttMethod.Cat or PttMethod.CatPortHandshake when s.OneWayUplink:
                return SstvTxBlock.OneWayCat;
            case PttMethod.Cat when !s.UplinkSupportsCatPtt:
                return SstvTxBlock.CatPttUnsupported;
            case PttMethod.SeparateComPort when string.IsNullOrWhiteSpace(ptt.SeparatePort):
                return SstvTxBlock.NoPttPort;
            case PttMethod.SeparateComPort when s.PttPortConflict:
                return SstvTxBlock.PttPortConflict;
        }

        if (s.OtherTransmitterBusy)
            return SstvTxBlock.OtherTransmitter;
        if (string.IsNullOrWhiteSpace(s.Callsign))
            return SstvTxBlock.NoCallsign;
        return SstvTxBlock.None;
    }

    /// <summary>Check again while on the air. Moving to another satellite or transponder stops the transmission.</summary>
    public static SstvTxBlock CheckWhileSending(SstvTxStation started, SstvTxStation now, PttOptions ptt, bool blockBelowHorizon)
    {
        if (now.IsStandby)
            return SstvTxBlock.Standby;
        if (now.IsMoon
            || !string.Equals(started.NoradId, now.NoradId, StringComparison.Ordinal)
            || !string.Equals(started.Transponder, now.Transponder, StringComparison.Ordinal))
            return SstvTxBlock.SatelliteChanged;
        // A missed propagation sample must not cut a picture short.
        if (now.ElevationDeg is null)
            now = now with { ElevationDeg = started.ElevationDeg };
        return Check(now, ptt, blockBelowHorizon);
    }

    public static SstvTxStation Station(
        string? noradId,
        LiveTrackerSnapshot snapshot,
        bool beaconOnly,
        bool isMoon,
        RigSettings rig,
        RigConnectionStatus status,
        bool supportsCatPtt,
        string? callsign,
        bool othersBusy,
        bool portConflict) => new()
    {
        NoradId = noradId,
        SatelliteName = snapshot.SatelliteName ?? "",
        Transponder = snapshot.ModeType ?? "",
        UplinkMode = snapshot.Mode ?? "",
        // The snapshot repeats the downlink as the uplink for receive-only transponders.
        UplinkHz = beaconOnly ? 0 : snapshot.UplinkHz,
        DownlinkHz = snapshot.DownlinkHz,
        IsMoon = isMoon,
        IsStandby = snapshot.IsStandby,
        ElevationDeg = snapshot.ElevationDeg,
        Callsign = callsign ?? "",
        RigEnabled = rig.Enabled,
        UplinkRig = rig.DualRadioEnabled ? rig.Uplink.Type : rig.Type,
        RigConnected = status.IsConnected,
        OneWayUplink = status.OneWayUplink,
        SdrConsoleStandalone = status.SdrConsoleStandalone,
        UplinkSupportsCatPtt = supportsCatPtt && status.StatusKind != RigStatusKind.Ts790SameBandDownlinkOnly,
        OtherTransmitterBusy = othersBusy,
        PttPortConflict = portConflict,
    };

    /// <summary>Whether to keep receiving during a transmission.</summary>
    public static bool IsFullDuplex(SstvDuplexMode mode, SstvTxStation s, bool sameBandHold = false)
    {
        if (mode != SstvDuplexMode.Auto)
            return mode == SstvDuplexMode.Full;
        if (sameBandHold || s.UplinkHz <= 0 || s.DownlinkHz <= 0)
            return false;
        var up = Logbook.AdifBandHelper.FromHz(s.UplinkHz);
        var down = Logbook.AdifBandHelper.FromHz(s.DownlinkHz);
        if (!string.IsNullOrEmpty(up) && !string.IsNullOrEmpty(down))
            return up != down;
        // Outside the listed bands, treat links more than 10% apart as crossband.
        return Math.Abs(s.UplinkHz - s.DownlinkHz) > 0.1 * Math.Min(s.UplinkHz, s.DownlinkHz);
    }

    public static bool CarriesAudio(string? uplinkMode)
    {
        var m = (uplinkMode ?? "").Trim().ToUpperInvariant();
        return !(m.StartsWith("CW", StringComparison.Ordinal) || m is "DV" or "DSTAR" or "D-STAR" or "C4FM");
    }

    /// <summary>Time from keying to unkeying.</summary>
    public static TimeSpan Airtime(SstvMode mode, PttOptions ptt) =>
        TimeSpan.FromSeconds(SstvEncoder.DurationSeconds(mode))
        + TimeSpan.FromMilliseconds(ptt.ClampedLeadMs + ptt.ClampedTailMs);

    public static TimeSpan Watchdog(TimeSpan airtime)
    {
        var limit = airtime + WatchdogMargin;
        return limit < MaxTransmission ? limit : MaxTransmission;
    }

    public static bool OutlastsPass(TimeSpan airtime, TimeSpan? remaining) => remaining is { } left && left < airtime;

    /// <summary>
    /// Time until the satellite drops below the horizon, looking no further than
    /// <paramref name="horizon"/>. Null when it stays up that long or is already down.
    /// </summary>
    public static TimeSpan? TimeToLos(Func<TimeSpan, double> elevationAt, TimeSpan horizon)
    {
        if (elevationAt(TimeSpan.Zero) < 0)
            return null;
        var step = TimeSpan.FromSeconds(15);
        for (var t = step; t <= horizon + step; t += step)
        {
            if (elevationAt(t) >= 0)
                continue;
            var lo = t - step;
            var hi = t;
            while (hi - lo > TimeSpan.FromSeconds(1))
            {
                var mid = lo + (hi - lo) / 2;
                if (elevationAt(mid) >= 0) lo = mid; else hi = mid;
            }

            return lo;
        }

        return null;
    }
}
