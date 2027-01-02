namespace OscarWatch.Core.Models;

/// <summary>
/// Serial dialect for <see cref="RotatorType.Prosistel"/>.
/// Combo / Combi-Track is the default because it matches the SK0QO az/el box.
/// </summary>
public enum ProsistelProtocol
{
    /// <summary>
    /// Combo / Combi-Track az+el: azimuth unit <c>A</c>, elevation unit <c>B</c>,
    /// angles in tenths of a degree.
    /// </summary>
    ComboAzEl = 0,

    /// <summary>
    /// CBOX 2003 / D-series az+el: azimuth unit <c>A</c>, elevation unit <c>E</c>,
    /// whole degrees.
    /// </summary>
    CboxAzEl = 1
}
