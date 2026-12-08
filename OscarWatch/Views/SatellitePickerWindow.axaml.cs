using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using OscarWatch.ViewModels;

namespace OscarWatch.Views;

public partial class SatellitePickerWindow : Window
{
    public SatellitePickerWindow()
    {
        InitializeComponent();
        SatelliteList.ContainerPrepared += OnSatelliteListContainerPrepared;
    }

    private static void OnSatelliteListContainerPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        if (e.Container is not ListBoxItem item)
            return;

        var isHeader = item.DataContext is SatellitePickerSectionHeaderViewModel;
        item.IsEnabled = !isHeader;
        item.Focusable = !isHeader;

        if (isHeader)
            item.Classes.Add("picker-section-header");
        else
            item.Classes.Remove("picker-section-header");
    }

    private async void OnOkClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SatellitePickerViewModel vm)
            await vm.SaveCommand.ExecuteAsync(null);
        Close(true);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
