using Avalonia.Controls;
using Avalonia.Input;
using OscarWatch.ViewModels;

namespace OscarWatch.Views;

public partial class PassRecordingPlayerWindow : Window
{
    public PassRecordingPlayerWindow()
    {
        InitializeComponent();
        KeyDown += OnKeyDown;
        Opened += OnOpened;
        Closed += OnClosed;
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        if (DataContext is not PassRecordingPlayerViewModel vm)
            return;

        WaveformControl.SeekRequested += (_, seconds) => vm.SeekFromWaveform(seconds);
        WaveformControl.HoverSecondsChanged += (_, seconds) => vm.UpdateHoverSeconds(seconds);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (DataContext is IDisposable disposable)
            disposable.Dispose();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is TextBox || DataContext is not PassRecordingPlayerViewModel vm)
            return;

        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        switch (e.Key)
        {
            case Key.Space:
                vm.TogglePlayPauseCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Left:
                if (shift)
                    vm.SeekBack60Command.Execute(null);
                else
                    vm.SeekBack10Command.Execute(null);
                e.Handled = true;
                break;
            case Key.Right:
                if (shift)
                    vm.SeekForward60Command.Execute(null);
                else
                    vm.SeekForward10Command.Execute(null);
                e.Handled = true;
                break;
            case Key.Home:
                vm.SeekStartCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.End:
                vm.SeekEndCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }
}
