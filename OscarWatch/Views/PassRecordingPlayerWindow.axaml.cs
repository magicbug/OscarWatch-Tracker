using Avalonia.Controls;
using Avalonia.Input;
using OscarWatch.Controls;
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
        if (Content is not Control root)
            return;

        var waveform = FindWaveform(root);
        if (waveform is not null && DataContext is PassRecordingPlayerViewModel vm)
            waveform.SeekRequested += (_, seconds) => vm.SeekFromWaveform(seconds);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (DataContext is IDisposable disposable)
            disposable.Dispose();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not PassRecordingPlayerViewModel vm)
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

    private static RecordingWaveformControl? FindWaveform(Control root)
    {
        if (root is RecordingWaveformControl waveform)
            return waveform;

        if (root is Panel panel)
        {
            foreach (var child in panel.Children)
            {
                if (child is Control control)
                {
                    var found = FindWaveform(control);
                    if (found is not null)
                        return found;
                }
            }
        }
        else if (root is Decorator decorator && decorator.Child is Control decorated)
        {
            return FindWaveform(decorated);
        }
        else if (root is ContentControl { Content: Control content })
        {
            return FindWaveform(content);
        }

        return null;
    }
}
