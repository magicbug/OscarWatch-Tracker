using Avalonia.Controls;
using Avalonia.Interactivity;

namespace OscarWatch.Views;

public partial class MutualPassVisualizerWindow : Window
{
    public MutualPassVisualizerWindow()
    {
        InitializeComponent();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private async void OnScreenshotClick(object? sender, RoutedEventArgs e) =>
        await PassWindowScreenshot.SaveAsync(this, ScreenshotRoot, "mutual-pass.png");
}
