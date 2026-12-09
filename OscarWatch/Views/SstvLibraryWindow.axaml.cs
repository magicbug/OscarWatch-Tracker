using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using OscarWatch.Localization;
using OscarWatch.Sstv;
using OscarWatch.ViewModels;
using Serilog;

namespace OscarWatch.Views;

public partial class SstvLibraryWindow : Window
{
    private static readonly ILogger Log = Serilog.Log.ForContext<SstvLibraryWindow>();

    public SstvLibraryWindow()
    {
        InitializeComponent();
        Opened += (_, _) => (DataContext as SstvLibraryViewModel)?.OnWindowOpened();
        Closed += (_, _) => (DataContext as SstvLibraryViewModel)?.Dispose();
    }

    private void OnThumbnailDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is not SstvLibraryViewModel vm || (sender as Control)?.DataContext is not SstvLibraryItem item)
            return;

        vm.SelectedItem = item;
        vm.OpenSelectedCommand.Execute(null);
    }

    private async void OnPostProcessClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SstvLibraryViewModel { SelectedItem: { } item } vm)
            return;

        Core.Sstv.SstvImage image;
        try
        {
            image = await Task.Run(() => SstvBitmap.LoadImage(item.Picture.Path)).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not load SSTV picture {Path} for post-processing", item.Picture.Path);
            return;
        }

        var ppVm = new SstvPostProcessViewModel(
            LocalizationService.Instance,
            image,
            item.Picture.Path,
            vm.Folder,
            item.Picture.ReceivedUtc,
            item.Picture.Mode,
            item.Picture.Satellite);

        var dialog = new SstvPostProcessWindow { DataContext = ppVm };
        var saved = await dialog.ShowDialog<bool?>(this).ConfigureAwait(true);
        if (saved == true && ppVm.SavedCopyPath is { } copyPath)
            vm.ReloadAndSelect(copyPath);
    }

    private async void OnDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SstvLibraryViewModel { SelectedItem: { } item } vm)
            return;

        var l = LocalizationService.Instance;
        var confirmed = await SimpleConfirmDialog.ShowAsync(
            this,
            l.Get("Sstv.Library.DeleteConfirm.Title"),
            l.Get("Sstv.Library.DeleteConfirm", Path.GetFileName(item.Picture.Path))).ConfigureAwait(true);
        if (confirmed)
            vm.DeleteSelected();
    }
}
