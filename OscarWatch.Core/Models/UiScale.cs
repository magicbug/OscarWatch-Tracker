namespace OscarWatch.Core.Models;

/// <summary>Allowed whole-window UI scale values and helpers.</summary>
public static class UiScale
{
    public const int DefaultPercent = 100;

    public static readonly int[] AllowedPercents = [80, 90, 100, 110, 125, 150];

    /// <summary>
    /// Snaps <paramref name="value"/> to the nearest allowed percent.
    /// Ties prefer the value closer to <see cref="DefaultPercent"/>.
    /// </summary>
    public static int ClampPercent(int value)
    {
        var best = DefaultPercent;
        var bestDistance = int.MaxValue;
        foreach (var allowed in AllowedPercents)
        {
            var distance = Math.Abs(allowed - value);
            if (distance < bestDistance
                || (distance == bestDistance
                    && Math.Abs(allowed - DefaultPercent) < Math.Abs(best - DefaultPercent)))
            {
                best = allowed;
                bestDistance = distance;
            }
        }

        return best;
    }

    public static double ToFactor(int percent) => ClampPercent(percent) / 100.0;
}
