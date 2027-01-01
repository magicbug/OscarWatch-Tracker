using OscarWatch.Core.Models;

namespace OscarWatch.Controls;

/// <summary>Bundled equirectangular Earth textures.</summary>
internal static class MapBasemapAssets
{
    public const string BlueMarbleUri = "avares://OscarWatch/Assets/Maps/world_map.jpg";
    public const string PoliticalUri = "avares://OscarWatch/Assets/Maps/world_map_political.png";

    public static MapBasemapStyle Normalise(MapBasemapStyle style) =>
        style == MapBasemapStyle.Political ? MapBasemapStyle.Political : MapBasemapStyle.BlueMarble;

    public static string UriFor(MapBasemapStyle style) =>
        Normalise(style) == MapBasemapStyle.Political ? PoliticalUri : BlueMarbleUri;

    public static string FileNameFor(MapBasemapStyle style) =>
        Normalise(style) == MapBasemapStyle.Political ? "world_map_political.png" : "world_map.jpg";
}
