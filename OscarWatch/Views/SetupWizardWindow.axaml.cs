using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using OscarWatch.Theme;
using OscarWatch.ViewModels;

namespace OscarWatch.Views;

public partial class SetupWizardWindow : Window
{
    public SetupWizardWindow()
    {
        InitializeComponent();
        UiScaleManager.ApplyToWindow(this);
        Opened += (_, _) => CallsignBox?.Focus();
    }

    private async void OnFinishClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SetupWizardViewModel vm)
            return;

        if (await vm.FinishAsync().ConfigureAwait(true))
            Close(true);
    }

    private async void OnSkipClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SetupWizardViewModel vm)
            await vm.MarkCompletedWithoutOverwritingAsync().ConfigureAwait(true);

        Close(false);
    }

    private async void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;

        e.Handled = true;
        if (DataContext is SetupWizardViewModel vm)
            await vm.MarkCompletedWithoutOverwritingAsync().ConfigureAwait(true);

        Close(false);
    }
}
