using OscarWatch.Core.Models;

namespace OscarWatch.Core.Ft4;

/// <summary>
/// Chooses the transponder the FT4 window should run. USB FT4 stays on the DATA-USB row.
/// SO-131 FM FT4 on a UTC Wednesday stays on an FM row so the radio remains in FM.
/// </summary>
public static class Ft4TransponderPicker
{
    public static SatelliteTransponderMode? PickFt4(
        IEnumerable<SatelliteTransponderMode> modes,
        SatelliteTransponderMode? current,
        string? satelliteName,
        string? noradId,
        DateTime utc)
    {
        var list = modes as IList<SatelliteTransponderMode> ?? modes.ToList();
        if (current is not null && Ft4SlotGate.IsFt4Transponder(current))
            return current;

        if (current?.IsFmMode == true
            && Ft4SatelliteEligibility.AllowsSo131FmFt4(satelliteName, noradId, utc))
        {
            var fmFt4 = list.FirstOrDefault(mode =>
                Ft4SlotGate.IsFt4Transponder(mode) && mode.IsFmMode);
            return fmFt4 ?? current;
        }

        return list.FirstOrDefault(mode =>
                Ft4SlotGate.IsFt4Transponder(mode) && !mode.IsFmMode)
            ?? list.FirstOrDefault(Ft4SlotGate.IsFt4Transponder);
    }
}
