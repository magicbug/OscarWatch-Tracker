using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OscarWatch.Core.Logbook;
using OscarWatch.Core.Models;
using OscarWatch.Localization;
using OscarWatch.ViewModels;

namespace OscarWatch.Views;

public static class N3fjpQueueDialog
{
    public static async Task ShowAsync(Window owner, QsoLogbookViewModel vm)
    {
        var l = LocalizationService.Instance;
        var waiting = await vm.ListN3fjpWaitingAsync().ConfigureAwait(true);

        var retryButton = new Button
        {
            Content = l.Get("Logbook.N3fjp.Queue.Retry"),
            MinWidth = 88,
            IsDefault = true
        };
        var closeButton = new Button
        {
            Content = l.Get("Logbook.N3fjp.Queue.Close"),
            MinWidth = 88,
            IsCancel = true
        };

        var list = new StackPanel { Spacing = 8 };
        if (waiting.Count == 0)
        {
            list.Children.Add(new TextBlock
            {
                Text = l.Get("Logbook.N3fjp.Queue.Empty"),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12
            });
        }
        else
        {
            foreach (var qso in waiting)
                list.Children.Add(BuildRow(qso));
        }

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { retryButton, closeButton }
        };

        var window = new Window
        {
            Title = l.Get("Logbook.N3fjp.Queue.Title"),
            Width = 520,
            MinHeight = 220,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Content = new DockPanel
            {
                Margin = new Thickness(16),
                Children =
                {
                    buttons,
                    new ScrollViewer
                    {
                        MaxHeight = 360,
                        Content = list,
                        Margin = new Thickness(0, 0, 0, 12)
                    }
                }
            }
        };
        DockPanel.SetDock(buttons, Avalonia.Controls.Dock.Bottom);

        retryButton.Click += async (_, _) =>
        {
            await vm.RetryN3fjpWaitingAsync().ConfigureAwait(true);
            window.Close();
        };
        closeButton.Click += (_, _) => window.Close();

        await window.ShowDialog(owner).ConfigureAwait(true);
    }

    private static Control BuildRow(QsoRecord qso)
    {
        var when = QsoLogbookTime.FormatLiveUtcClock(qso.QsoUtc, use24HourClock: true, System.Globalization.CultureInfo.InvariantCulture);
        var error = string.IsNullOrWhiteSpace(qso.N3fjpForwardLastError)
            ? ""
            : qso.N3fjpForwardLastError;
        var line = string.IsNullOrWhiteSpace(error)
            ? $"{when}  {qso.Call}"
            : $"{when}  {qso.Call}  {error}";
        return new TextBlock
        {
            Text = line,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            FontFamily = new FontFamily("Consolas,Courier New,monospace")
        };
    }
}
