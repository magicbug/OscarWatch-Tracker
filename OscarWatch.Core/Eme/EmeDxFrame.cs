namespace OscarWatch.Core.Eme;

/// <summary>The Moon as seen from the other station, with the figures that need both stations.</summary>
/// <param name="Locator">The other station's locator.</param>
/// <param name="Sample">The Moon at the centre of the locator's square.</param>
/// <param name="IsUp">Whether the Moon is up there under the elevation limit and the maximum (the horizon mask is for this station only).</param>
/// <param name="MutualShiftHz">
/// The shift of the other station's signal as you hear it, <c>-f (v me + v dx) / c</c>, when it transmits on the
/// nominal frequency. Null with no valid frequency.
/// </param>
/// <param name="Next">The other station's next Moon rise or set, or null if there is none within three days.</param>
/// <param name="IsNextEventPending">True while the rise and set search has not finished.</param>
/// <param name="SpatialOffsetDeg">
/// Offset between the two stations' linear polarisation planes, minus 90 to plus 90 degrees. Null when the Moon is
/// below the horizon at either station, because there is no common view. It is a number for linear antennas.
/// </param>
/// <param name="Faraday">Estimated one-way Faraday rotation at the other station, or null when below its horizon.</param>
public sealed record EmeDxFrame(
    string Locator,
    MoonSample Sample,
    bool IsUp,
    double? MutualShiftHz,
    MoonNextEvent? Next,
    bool IsNextEventPending,
    double? SpatialOffsetDeg,
    FaradayEstimate? Faraday = null);
