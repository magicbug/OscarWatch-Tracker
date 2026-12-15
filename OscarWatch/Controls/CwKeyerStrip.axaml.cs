using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using OscarWatch.ViewModels;

namespace OscarWatch.Controls;

/// <summary>
/// Shared F1 to F12 CW keyer strip for the logbook and the CW decoder.
/// DataContext is a <see cref="ViewModels.CwKeyerPanelViewModel"/>.
/// </summary>
public partial class CwKeyerStrip : UserControl
{
    public static readonly StyledProperty<bool> ShowStatusProperty =
        AvaloniaProperty.Register<CwKeyerStrip, bool>(nameof(ShowStatus));

    public CwKeyerStrip()
    {
        InitializeComponent();
    }

    /// <summary>Shows the keyer status line under the buttons (used on the decoder).</summary>
    public bool ShowStatus
    {
        get => GetValue(ShowStatusProperty);
        set => SetValue(ShowStatusProperty, value);
    }

    private void OnKeyboardClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not CwKeyerPanelViewModel panel)
            return;

        var owner = this.GetVisualRoot() as Window;
        if (owner is null)
            return;

        panel.ToggleKeyboardFromStrip(owner);
    }

    private void OnEditMessagesPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint((Visual?)sender ?? this).Properties.IsRightButtonPressed)
            return;

        e.Handled = true;
        _ = OpenEditMessagesAsync();
    }

    private async Task OpenEditMessagesAsync()
    {
        if (DataContext is not CwKeyerPanelViewModel panel)
            return;

        var owner = this.GetVisualRoot() as Window;
        if (owner is null)
            return;

        await panel.OpenKeyerSettingsAsync(owner).ConfigureAwait(true);
    }
}
