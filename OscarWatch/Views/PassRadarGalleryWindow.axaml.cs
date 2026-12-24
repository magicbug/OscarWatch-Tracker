using Avalonia.Controls;
using Avalonia.Interactivity;

namespace OscarWatch.Views;

public partial class PassRadarGalleryWindow : Window
{
    public PassRadarGalleryWindow()
    {
        InitializeComponent();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private async void OnScreenshotClick(object? sender, RoutedEventArgs e) =>
        await PassWindowScreenshot.SaveAsync(this, ScreenshotRoot, "pass-radar-gallery.png");
}
