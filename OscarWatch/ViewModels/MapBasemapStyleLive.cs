using OscarWatch;
using OscarWatch.Controls;
using OscarWatch.Core.Models;
using OscarWatch.Core.Services;

namespace OscarWatch.ViewModels;

/// <summary>
/// The map style the operator is looking at. Settings previews onto the main window
/// before Save, so open maps follow that until Cancel puts the saved style back.
/// </summary>
internal static class MapBasemapStyleLive
{
    public static MapBasemapStyle Current(ISettingsService settings)
    {
        if (App.MainWindow?.DataContext is MainViewModel main)
            return MapBasemapAssets.Normalise(main.MapBasemapStyle);

        return MapBasemapAssets.Normalise(settings.Current.MapBasemapStyle);
    }
}
