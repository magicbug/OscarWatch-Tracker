using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using OscarWatch.Localization;
using OscarWatch.ViewModels;

namespace OscarWatch.Views;

public partial class SstvWindow : Window
{
    public SstvWindow()
    {
        InitializeComponent();
        Opened += OnOpened;
        Closed += OnClosed;
        Tabs.SelectionChanged += (_, e) =>
        {
            if (ReferenceEquals(e.Source, Tabs))
                EnsureTransmitView();
        };
        AddHandler(KeyDownEvent, OnAbortKey, RoutingStrategies.Tunnel);
    }

    private void EnsureTransmitView()
    {
        if (Tabs.SelectedIndex == 1 && TransmitTab.Content is null && DataContext is SstvViewModel vm)
            TransmitTab.Content = new SstvTxView { DataContext = vm.Tx };
    }

    private void OnAbortKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DataContext is SstvViewModel { IsTransmitting: true } vm)
        {
            vm.Tx.AbortCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        if (DataContext is not SstvViewModel vm)
            return;

        if (vm.SavedWindowSize is { } size)
        {
            Width = Math.Max(MinWidth, size.Width);
            Height = Math.Max(MinHeight, size.Height);
        }

        vm.OnWindowOpened();
        EnsureTransmitView();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (DataContext is not SstvViewModel vm)
            return;

        vm.SavedWindowSize = (Width, Height);
        vm.OnWindowClosed();
    }

    private void OnShowLiveClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SstvViewModel vm)
            vm.SelectedGalleryItem = null;
    }

    private void OnPicturePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not SstvViewModel { IsMarkingSlant: true } vm
            || sender is not Image { Source: Bitmap bitmap } image
            || image.Bounds.Width <= 0 || image.Bounds.Height <= 0)
            return;

        var p = e.GetPosition(image);
        vm.AddSlantPoint(
            p.X / image.Bounds.Width * bitmap.PixelSize.Width,
            p.Y / image.Bounds.Height * bitmap.PixelSize.Height);
        e.Handled = true;
    }

    private SstvLibraryWindow? _library;

    private void OnOpenLibraryClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SstvViewModel vm)
            return;

        if (_library is { IsVisible: true })
        {
            _library.Activate();
            return;
        }

        _library = new SstvLibraryWindow
        {
            DataContext = new SstvLibraryViewModel(LocalizationService.Instance, vm.PictureFolder),
        };
        _library.Closed += (_, _) => _library = null;
        _library.Show(this);
    }

    private async void OnPostProcessClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SstvViewModel { SelectedGalleryItem: { } item } vm)
            return;

        var ppVm = new SstvPostProcessViewModel(
            LocalizationService.Instance,
            item.Picture.Decoded.Image,
            item.SavedPath,
            vm.PictureFolder,
            item.Picture.ReceivedUtc,
            item.Picture.Decoded.Mode,
            item.Picture.Satellite,
            item.Picture.Decoded.LineQuality);

        var dialog = new SstvPostProcessWindow { DataContext = ppVm };
        var saved = await dialog.ShowDialog<bool?>(this).ConfigureAwait(true);
        if (saved == true && ppVm.SavedCopyPath is { } copyPath && ppVm.SavedImage is { } copyImage)
            vm.AddPostProcessedCopy(item, copyImage, copyPath);
    }

    private void OnHelpClick(object? sender, RoutedEventArgs e) =>
        Help.HelpLauncher.TryOpenHelp(Tabs.SelectedIndex == 1 ? "sstv#transmit" : "sstv");

    private async void OnSettingsClick(object? sender, RoutedEventArgs e) =>
        await ShowSettingsAsync(transmit: Tabs.SelectedIndex == 1).ConfigureAwait(true);

    internal async Task ShowSettingsAsync(bool transmit)
    {
        if (DataContext is not SstvViewModel vm)
            return;

        vm.RefreshShareAvailability();
        var dialog = new SstvSettingsWindow { DataContext = vm };
        if (transmit)
            dialog.ShowTransmitTab();
        await dialog.ShowDialog(this).ConfigureAwait(true);
    }

    private async void OnDecodeRecordingClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SstvViewModel vm)
            return;

        var l = LocalizationService.Instance;
        IStorageFolder? startFolder = null;
        try
        {
            Directory.CreateDirectory(vm.PictureFolder);
            startFolder = await StorageProvider.TryGetFolderFromPathAsync(vm.PictureFolder).ConfigureAwait(true);
        }
        catch (Exception)
        {
            // The picker opens in its default folder instead.
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = l.Get("Sstv.Picker.Title"),
            AllowMultiple = false,
            SuggestedStartLocation = startFolder,
            FileTypeFilter =
            [
                new FilePickerFileType(l.Get("Sstv.Picker.Audio")) { Patterns = ["*.wav", "*.mp3", "*.flac", "*.ogg", "*.m4a"] },
            ],
        }).ConfigureAwait(true);

        if (files.Count == 0)
            return;

        await vm.DecodeRecordingAsync(files[0].Path.LocalPath).ConfigureAwait(true);
    }
}
