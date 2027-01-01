namespace OscarWatch.Core.Models;

/// <summary>Which Earth texture the world map and Earth View draw.</summary>
public enum MapBasemapStyle
{
    /// <summary>Satellite imagery. Historical default.</summary>
    BlueMarble = 0,

    /// <summary>Country fills and borders, with no satellite imagery.</summary>
    Political = 1,
}
