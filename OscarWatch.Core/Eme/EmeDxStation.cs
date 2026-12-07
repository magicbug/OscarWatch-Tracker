using System.Text.RegularExpressions;
using OscarWatch.Core.Geo;

namespace OscarWatch.Core.Eme;

/// <summary>The station at the other end of an EME contact, known only by its Maidenhead locator.</summary>
/// <param name="Locator">The locator in upper case, 4, 6 or 8 characters.</param>
/// <param name="Position">The centre of the locator's square at sea level.</param>
public sealed record EmeDxStation(string Locator, StationPosition Position)
{
    private static readonly Regex LocatorPattern = new(
        "^[A-R]{2}[0-9]{2}([A-X]{2}([0-9]{2})?)?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>True when <paramref name="text"/> is a 4, 6 or 8 character Maidenhead locator.</summary>
    public static bool IsValidLocator(string? text) =>
        !string.IsNullOrWhiteSpace(text) && LocatorPattern.IsMatch(text.Trim());

    /// <summary>The station for a locator, or null when the text is empty or is not a locator.</summary>
    public static EmeDxStation? TryParse(string? text)
    {
        if (!IsValidLocator(text))
            return null;
        var locator = text!.Trim().ToUpperInvariant();
        var (lat, lon) = MaidenheadGrid.ToLatLonCenter(locator);
        return new EmeDxStation(locator, new StationPosition(lat, lon, 0.0));
    }
}
