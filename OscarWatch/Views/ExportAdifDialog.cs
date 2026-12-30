using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using OscarWatch.Core.Logbook;
using OscarWatch.Localization;

namespace OscarWatch.Views;

public sealed class ExportAdifDialogResult
{
    public required QsoAdifExportOptions Options { get; init; }
}

public static class ExportAdifDialog
{
    private static Border MakeCard(Control child, bool inset = false) => new()
    {
        [!Border.BackgroundProperty] = new DynamicResourceExtension(
            inset ? "ThemeInsetBackgroundBrush" : "ThemeSubtlePanelBackgroundBrush"),
        [!Border.BorderBrushProperty] = new DynamicResourceExtension("SystemControlForegroundBaseLowBrush"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(12, 10),
        Child = child
    };

    private static TextBlock MakeSecondaryText(string text, double fontSize = 12) => new()
    {
        Text = text,
        FontSize = fontSize,
        TextWrapping = TextWrapping.Wrap,
        [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("ThemeSecondaryForegroundBrush")
    };

    public static async Task<ExportAdifDialogResult?> ShowAsync(
        Window owner,
        QsoAdifExportDialogDefaults defaults,
        Func<QsoAdifExportOptions, Task<int>> countExportQsosAsync)
    {
        var l = LocalizationService.Instance;
        ExportAdifDialogResult? result = null;

        var hasSelection = defaults.SelectedCount > 0;
        var preferSelected = defaults.InitialScope == QsoAdifExportScope.Selected && hasSelection;

        var selectedScopeRadio = new RadioButton
        {
            Content = defaults.SelectedCount switch
            {
                0 => l.Get("Logbook.ExportAdif.Dialog.Scope.SelectedNone"),
                1 => l.Get("Logbook.ExportAdif.Dialog.Scope.SelectedOne"),
                _ => l.Get("Logbook.ExportAdif.Dialog.Scope.SelectedMany", defaults.SelectedCount)
            },
            IsEnabled = hasSelection,
            IsChecked = preferSelected,
            GroupName = "ExportScope"
        };

        var allScopeRadio = new RadioButton
        {
            Content = l.Get("Logbook.ExportAdif.Dialog.Scope.All"),
            IsChecked = !preferSelected,
            GroupName = "ExportScope"
        };

        var dateRangeRadio = new RadioButton
        {
            Content = l.Get("Logbook.ExportAdif.Dialog.Scope.DateRange"),
            GroupName = "ExportScope"
        };

        var fromDatePicker = new DatePicker
        {
            SelectedDate = defaults.FromUtcDate,
            IsEnabled = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinWidth = 220
        };

        var toDatePicker = new DatePicker
        {
            SelectedDate = defaults.ToUtcDate,
            IsEnabled = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinWidth = 220
        };

        var dateRangePanel = new StackPanel
        {
            Margin = new Thickness(24, 6, 0, 0),
            IsEnabled = false,
            Spacing = 8,
            Children =
            {
                new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        MakeSecondaryText(l.Get("Logbook.ExportAdif.Dialog.FromUtc")),
                        fromDatePicker
                    }
                },
                new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        MakeSecondaryText(l.Get("Logbook.ExportAdif.Dialog.ToUtc")),
                        toDatePicker
                    }
                }
            }
        };

        var countText = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };

        var countPill = new Border
        {
            [!Border.BackgroundProperty] = new DynamicResourceExtension("ThemeInsetBackgroundBrush"),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension("SystemControlForegroundBaseLowBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 4),
            VerticalAlignment = VerticalAlignment.Center,
            Child = countText
        };

        var forLotwCheckBox = new CheckBox
        {
            Content = l.Get("Logbook.ExportAdif.Dialog.ForLotw"),
            IsChecked = defaults.ForLotw
        };

        var exportButton = new Button
        {
            Content = l.Get("Logbook.ExportAdif.Dialog.Export"),
            Classes = { "dialog-footer", "accent" },
            MinWidth = 96,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            IsDefault = true
        };

        var cancelButton = new Button
        {
            Content = l.Get("Common.Cancel"),
            Classes = { "dialog-footer" },
            MinWidth = 88,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            IsCancel = true
        };

        var footerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 12,
            Margin = new Thickness(0, 6, 0, 0)
        };
        Grid.SetColumn(countPill, 0);
        countPill.HorizontalAlignment = HorizontalAlignment.Left;
        var buttonStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { cancelButton, exportButton }
        };
        Grid.SetColumn(buttonStack, 1);
        footerGrid.Children.Add(countPill);
        footerGrid.Children.Add(buttonStack);

        var scopeCard = MakeCard(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                allScopeRadio,
                selectedScopeRadio,
                dateRangeRadio,
                dateRangePanel
            }
        });

        var lotwCard = MakeCard(forLotwCheckBox, inset: true);

        var window = new Window
        {
            Title = l.Get("Logbook.ExportAdif.Dialog.Title"),
            Width = 520,
            MinWidth = 420,
            MinHeight = 240,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Spacing = 12,
                Children =
                {
                    MakeSecondaryText(l.Get("Logbook.ExportAdif.Dialog.Intro")),
                    scopeCard,
                    lotwCard,
                    footerGrid
                }
            }
        };

        QsoAdifExportOptions BuildOptions()
        {
            var useSelected = selectedScopeRadio.IsChecked == true;
            var useDateRange = dateRangeRadio.IsChecked == true;
            var fromDate = (fromDatePicker.SelectedDate ?? defaults.FromUtcDate).UtcDateTime.Date;
            var toDate = (toDatePicker.SelectedDate ?? defaults.ToUtcDate).UtcDateTime.Date;
            var (normalizedFrom, normalizedTo) = QsoLogbookExportRange.NormalizeUtcDates(fromDate, toDate);

            return new QsoAdifExportOptions
            {
                Scope = useSelected
                    ? QsoAdifExportScope.Selected
                    : useDateRange
                        ? QsoAdifExportScope.DateRange
                        : QsoAdifExportScope.All,
                FromUtcDate = normalizedFrom,
                ToUtcDate = normalizedTo,
                ForLotw = forLotwCheckBox.IsChecked == true
            };
        }

        async Task RefreshPreviewAsync()
        {
            var options = BuildOptions();
            var count = await countExportQsosAsync(options).ConfigureAwait(true);
            countText.Text = count switch
            {
                0 => l.Get("Logbook.ExportAdif.Dialog.CountNone"),
                1 => l.Get("Logbook.ExportAdif.Dialog.CountOne"),
                _ => l.Get("Logbook.ExportAdif.Dialog.CountMany", count)
            };
            exportButton.IsEnabled = count > 0;
        }

        void SetDateRangeEnabled(bool enabled)
        {
            dateRangePanel.IsEnabled = enabled;
            fromDatePicker.IsEnabled = enabled;
            toDatePicker.IsEnabled = enabled;
        }

        selectedScopeRadio.IsCheckedChanged += async (_, _) =>
        {
            if (selectedScopeRadio.IsChecked != true)
                return;

            SetDateRangeEnabled(false);
            await RefreshPreviewAsync().ConfigureAwait(true);
        };

        allScopeRadio.IsCheckedChanged += async (_, _) =>
        {
            if (allScopeRadio.IsChecked != true)
                return;

            SetDateRangeEnabled(false);
            await RefreshPreviewAsync().ConfigureAwait(true);
        };

        dateRangeRadio.IsCheckedChanged += async (_, _) =>
        {
            if (dateRangeRadio.IsChecked != true)
                return;

            SetDateRangeEnabled(true);
            await RefreshPreviewAsync().ConfigureAwait(true);
        };

        fromDatePicker.SelectedDateChanged += async (_, _) => await RefreshPreviewAsync().ConfigureAwait(true);
        toDatePicker.SelectedDateChanged += async (_, _) => await RefreshPreviewAsync().ConfigureAwait(true);

        exportButton.Click += (_, _) =>
        {
            var options = BuildOptions();
            result = new ExportAdifDialogResult { Options = options };
            window.Close();
        };
        cancelButton.Click += (_, _) => window.Close();

        window.Opened += async (_, _) => await RefreshPreviewAsync().ConfigureAwait(true);
        await window.ShowDialog(owner).ConfigureAwait(true);
        return result;
    }
}
