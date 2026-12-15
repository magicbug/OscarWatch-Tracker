using Avalonia.Controls;
using Avalonia.Interactivity;
using OscarWatch.ViewModels;

namespace OscarWatch.Views;

public partial class CwSettingsWindow : Window
{
    public CwSettingsWindow()
    {
        InitializeComponent();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private async void OnEditKeyerSettingsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not CwViewModel vm)
            return;

        await vm.CwKeyer.OpenKeyerSettingsAsync(this).ConfigureAwait(true);
        vm.PrepareSettingsDialog();
    }
}
