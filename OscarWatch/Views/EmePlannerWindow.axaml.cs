using Avalonia.Controls;
using Avalonia.Interactivity;
using OscarWatch.Core.Eme;
using OscarWatch.ViewModels;

namespace OscarWatch.Views;

public partial class EmePlannerWindow : Window
{
    public EmePlannerWindow()
    {
        InitializeComponent();
    }

    private EmePlannerViewModel Vm => (EmePlannerViewModel)DataContext!;

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void OnChartSampleHovered(object? sender, EmePlannerElevationSample sample) =>
        Vm.OnElevationSampleHovered(sample);

    private async void OnExportAllClick(object? sender, RoutedEventArgs e) =>
        await Vm.ExportAllWindowsIcsAsync(this);

    private void OnAlertClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: EmePlannerWindowRow row })
            Vm.ToggleWindowAlert(row);
    }

    private async void OnExportSkedClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: EmePlannerWindowRow row })
            await Vm.ExportWindowIcsAsync(this, row);
    }
}