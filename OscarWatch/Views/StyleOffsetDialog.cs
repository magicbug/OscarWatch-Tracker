using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OscarWatch.Core.Radio;
using OscarWatch.Localization;
using OscarWatch.ViewModels;

namespace OscarWatch.Views;

internal static class StyleOffsetDialog
{
    internal static Task<StyleOffsetChoice> ShowAsync(Window owner, StyleOffsetPrompt prompt)
    {
        var l = LocalizationService.Instance;
        var target = l.Get(prompt.ToCw ? "Moon.RadioMode.Cw" : "Freq.Voice");
        var window = new Window
        {
            Title = l.Get("Freq.StyleOffsetTitle", prompt.Satellite, target),
            Width = 480,
            CanResize = false,
            ShowInTaskbar = false,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        Button Option(string key, OperatingStyleOffsets offsets, StyleOffsetChoice choice)
        {
            var label = l.Get(key);
            var rx = $"{l.Get("Freq.OffsetToggleRx")} {offsets.RxKHz * 1000:+0;-0;0} Hz";
            var tx = $"{l.Get("Freq.OffsetToggleTx")} {offsets.TxKHz * 1000:+0;-0;0} Hz";
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,112,112"), ColumnSpacing = 8 };
            row.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold });
            var receive = new TextBlock { Text = rx, HorizontalAlignment = HorizontalAlignment.Right };
            var transmit = new TextBlock { Text = tx, HorizontalAlignment = HorizontalAlignment.Right };
            Grid.SetColumn(receive, 1);
            Grid.SetColumn(transmit, 2);
            row.Children.Add(receive);
            row.Children.Add(transmit);
            var button = new Button
            {
                Content = row,
                Padding = new Thickness(12),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            Avalonia.Automation.AutomationProperties.SetName(button, $"{label}, {rx}, {tx}");
            button.Click += (_, _) => window.Close(choice);
            return button;
        }

        var carry = Option("Freq.StyleOffsetCarry", prompt.Carried, StyleOffsetChoice.Carry);
        carry.IsEnabled = prompt.CanCarry;
        var cancel = new Button
        {
            Content = l.Get("Common.Cancel"),
            IsCancel = true,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 0, 0)
        };
        cancel.Click += (_, _) => window.Close(StyleOffsetChoice.Cancel);
        window.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 8,
            Children =
            {
                new TextBlock
                {
                    Text = l.Get("Freq.StyleOffsetHint", prompt.PitchHz),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 8)
                },
                Option("Freq.StyleOffsetStored", prompt.Stored, StyleOffsetChoice.Stored),
                carry,
                new TextBlock
                {
                    IsVisible = !prompt.CanCarry,
                    Text = l.Get("Freq.StyleOffsetLimit", FrequencyOverlayViewModel.OffsetMaxKHz),
                    TextWrapping = TextWrapping.Wrap
                },
                cancel
            }
        };
        return window.ShowDialog<StyleOffsetChoice>(owner);
    }
}
