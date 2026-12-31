using Avalonia.Input;
using OscarWatch.Core.Cw;

namespace OscarWatch.Cw;

/// <summary>Page Up and Page Down CW speed keys, in the N1MM style.</summary>
internal static class CwKeyerSpeedKeys
{
    public static bool TryGetDelta(KeyEventArgs e, out int deltaWpm)
    {
        deltaWpm = 0;
        if (e.Key is not (Key.PageUp or Key.PageDown))
            return false;
        if (e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift))
            return false;

        var step = e.KeyModifiers == KeyModifiers.Shift
            ? CwKeyerSettings.SecondarySpeedStepWpm
            : CwKeyerSettings.PrimarySpeedStepWpm;
        deltaWpm = e.Key == Key.PageUp ? step : -step;
        return true;
    }
}
