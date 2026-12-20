using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;

namespace OscarWatch.Services;

/// <summary>Holds the live dual-radio leg swap for this window. Not written to settings.</summary>
public sealed class DualRadioLegSwapState
{
    public bool Swapped { get; private set; }

    public void SetSwapped(bool swapped) => Swapped = swapped;

    public RigSettings Resolve(RigSettings persisted) =>
        DualRadioLegSwap.ForController(persisted, Swapped);
}
