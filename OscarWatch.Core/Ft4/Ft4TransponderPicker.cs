using OscarWatch.Core.Models;

namespace OscarWatch.Core.Ft4;

/// <summary>
/// Chooses the transponder the FT4 window should run. USB FT4 stays on the DATA-USB row.
/// Opening FT4 from an FM row, including the SO-131 repeater, selects that USB path.
/// </summary>
public static class Ft4TransponderPicker
{
    public static SatelliteTransponderMode? PickFt4(
        IEnumerable<SatelliteTransponderMode> modes,
        SatelliteTransponderMode? current)
    {
        var list = modes as IList<SatelliteTransponderMode> ?? modes.ToList();
        if (current is not null && Ft4SlotGate.IsFt4Transponder(current) && !current.IsFmMode)
            return current;

        return list.FirstOrDefault(mode =>
            Ft4SlotGate.IsFt4Transponder(mode) && !mode.IsFmMode);
    }
}
