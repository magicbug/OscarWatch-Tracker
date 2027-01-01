using OscarWatch.Controls;
using OscarWatch.Core.Models;

namespace OscarWatch.Tests;

public sealed class MapBasemapStyleTests
{
    [Fact]
    public void Default_settings_use_blue_marble()
    {
        Assert.Equal(MapBasemapStyle.BlueMarble, new AppSettings().MapBasemapStyle);
    }

    [Fact]
    public void Unknown_style_falls_back_to_blue_marble()
    {
        Assert.Equal(MapBasemapStyle.BlueMarble, MapBasemapAssets.Normalise((MapBasemapStyle)99));
        Assert.Equal(MapBasemapAssets.BlueMarbleUri, MapBasemapAssets.UriFor((MapBasemapStyle)99));
    }

    [Fact]
    public void Political_style_uses_the_country_map_asset()
    {
        Assert.Equal(MapBasemapStyle.Political, MapBasemapAssets.Normalise(MapBasemapStyle.Political));
        Assert.Equal(MapBasemapAssets.PoliticalUri, MapBasemapAssets.UriFor(MapBasemapStyle.Political));
        Assert.Equal("world_map_political.png", MapBasemapAssets.FileNameFor(MapBasemapStyle.Political));
    }

    [Fact]
    public void Political_map_asset_is_4096_by_2048()
    {
        var path = FindRepoFile(Path.Combine("OscarWatch", "Assets", "Maps", "world_map_political.png"));
        Assert.True(File.Exists(path), path);

        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream);
        Assert.Equal(0x89, reader.ReadByte());
        Assert.Equal((byte)'P', reader.ReadByte());
        Assert.Equal((byte)'N', reader.ReadByte());
        Assert.Equal((byte)'G', reader.ReadByte());
        stream.Position = 16;
        var width = ReadBigEndianInt32(reader);
        var height = ReadBigEndianInt32(reader);
        Assert.Equal(4096, width);
        Assert.Equal(2048, height);
    }

    private static string FindRepoFile(string relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, relativePath);
            if (File.Exists(candidate))
                return candidate;
            directory = directory.Parent;
        }

        return Path.Combine(AppContext.BaseDirectory, relativePath);
    }

    private static int ReadBigEndianInt32(BinaryReader reader)
    {
        var bytes = reader.ReadBytes(4);
        if (BitConverter.IsLittleEndian)
            Array.Reverse(bytes);
        return BitConverter.ToInt32(bytes, 0);
    }
}
