using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using OscarWatch.Core.Sstv;
using OscarWatch.Localization;
using OscarWatch.ViewModels;

namespace OscarWatch.Views;

public partial class SstvTxView : UserControl
{
    public SstvTxView()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnShortcut, RoutingStrategies.Bubble);
    }

    private SstvTxViewModel? Vm => DataContext as SstvTxViewModel;

    private void OnShortcut(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm || e.Handled || e.Source is TextBox || !e.KeyModifiers.HasFlag(KeyModifiers.Control))
            return;
        if (e.Key == Key.Z && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            vm.UndoCommand.Execute(null);
        else if (e.Key is Key.Y or Key.Z)
            vm.RedoCommand.Execute(null);
        else
            return;
        e.Handled = true;
    }

    private void OnToggleLayerVisibilityClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SstvTxLayerItem item })
            Vm?.ToggleLayerVisibilityCommand.Execute(item);
        e.Handled = true;
    }

    private async void OnAddImageClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = LocalizationService.Instance.Get("Sstv.Tx.AddImage"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("PNG, JPEG, BMP, WebP") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.webp", "*.gif"] },
            ],
        }).ConfigureAwait(true);
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
            await vm.ImportImageAsync(path).ConfigureAwait(true);
    }

    private async void OnExportClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = LocalizationService.Instance.Get("Sstv.SavePicture"),
            SuggestedFileName = "tx_" + SstvPaths.PictureStem(DateTime.UtcNow, vm.SelectedMode, null) + ".png",
            DefaultExtension = "png",
            FileTypeChoices = [new FilePickerFileType("PNG") { Patterns = ["*.png"] }],
        }).ConfigureAwait(true);
        if (file?.TryGetLocalPath() is { } path)
            vm.ExportPng(path);
    }

    private void OnTemplateDoubleTapped(object? sender, TappedEventArgs e) => Vm?.LoadTemplateCommand.Execute(null);
    private void OnHistoryDoubleTapped(object? sender, TappedEventArgs e) => Vm?.LoadHistoryCommand.Execute(null);

    private async void OnDeleteTemplateClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is { CanDeleteTemplate: true } vm && await ConfirmDelete(vm.SelectedTemplate!.Label))
            vm.DeleteTemplateCommand.Execute(null);
    }

    private async void OnDeleteHistoryClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is { CanDeleteHistory: true } vm && await ConfirmDelete(vm.SelectedHistory!.Label))
            vm.DeleteHistoryCommand.Execute(null);
    }

    private async Task<bool> ConfirmDelete(string label)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
            return false;
        var l = LocalizationService.Instance;
        return await SimpleConfirmDialog.ShowAsync(owner, l.Get("Common.Delete"), l.Get("Sstv.Library.DeleteConfirm", label),
            l.Get("Common.Delete"), confirmByDefault: false).ConfigureAwait(true);
    }
}
