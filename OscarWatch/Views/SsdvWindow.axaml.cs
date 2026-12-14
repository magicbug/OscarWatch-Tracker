using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using OscarWatch.Localization;
using OscarWatch.ViewModels;

namespace OscarWatch.Views;

public partial class SsdvWindow : Window
{
    public SsdvWindow()
    {
        InitializeComponent();
        Opened += OnOpened;
        Closed += OnClosed;
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        if (DataContext is not SsdvViewModel vm)
            return;

        if (vm.SavedWindowSize is { } size)
        {
            Width = Math.Max(MinWidth, size.Width);
            Height = Math.Max(MinHeight, size.Height);
        }

        vm.OnWindowOpened();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (DataContext is not SsdvViewModel vm)
            return;

        vm.SavedWindowSize = (Width, Height);
        vm.OnWindowClosed();
    }

    private async void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SsdvViewModel vm)
            return;

        var dialog = new SsdvSettingsWindow { DataContext = vm };
        await dialog.ShowDialog(this).ConfigureAwait(true);
    }

    private async void OnImportPacketsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SsdvViewModel vm)
            return;

        var l = LocalizationService.Instance;
        IStorageFolder? startFolder = null;
        try
        {
            Directory.CreateDirectory(vm.PictureFolder);
            startFolder = await StorageProvider.TryGetFolderFromPathAsync(vm.PictureFolder).ConfigureAwait(true);
        }
        catch
        {
            // Fall back to default picker folder.
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = l.Get("Ssdv.Picker.Title"),
            AllowMultiple = true,
            SuggestedStartLocation = startFolder,
            FileTypeFilter =
            [
                new FilePickerFileType(l.Get("Ssdv.Picker.Packets")) { Patterns = ["*.ssdv", "*.bin"] },
            ],
        }).ConfigureAwait(true);

        foreach (var file in files)
            await vm.ImportPacketFileAsync(file.Path.LocalPath).ConfigureAwait(true);
    }

    private async void OnDecodeWavClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SsdvViewModel vm)
            return;

        var l = LocalizationService.Instance;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = l.Get("Ssdv.Picker.WavTitle"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(l.Get("Ssdv.Picker.Wav")) { Patterns = ["*.wav"] },
            ],
        }).ConfigureAwait(true);

        if (files.Count == 0)
            return;

        await vm.DecodeWavFileAsync(files[0].Path.LocalPath).ConfigureAwait(true);
    }
}
