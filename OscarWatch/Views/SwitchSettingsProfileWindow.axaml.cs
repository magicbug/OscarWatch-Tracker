using Avalonia.Controls;
using Avalonia.Interactivity;
using OscarWatch.Core.Services;
using OscarWatch.Localization;

namespace OscarWatch.Views;

public sealed record SwitchSettingsProfileResult(string? ProfileId, bool OpenNew, bool OpenManage);

public partial class SwitchSettingsProfileWindow : Window
{
    private readonly ISettingsProfileService _profiles;
    private readonly ILocalizationService _l;
    private readonly List<(string Id, RadioButton Button)> _choices = [];

    public SwitchSettingsProfileWindow()
        : this(null!, LocalizationService.Instance)
    {
    }

    public SwitchSettingsProfileWindow(ISettingsProfileService profiles, ILocalizationService localization)
    {
        _profiles = profiles;
        _l = localization;
        InitializeComponent();
        if (profiles is null)
            return;

        foreach (var entry in profiles.Profiles)
        {
            var summary = profiles.GetSummary(entry.Id);
            var radio = summary.RadioLabel == "none" ? _l.Get("Profiles.Radio.None") : summary.RadioLabel;
            var callsign = string.IsNullOrWhiteSpace(summary.Callsign) ? "-" : summary.Callsign;
            var grid = string.IsNullOrWhiteSpace(summary.GridSquare) ? "-" : summary.GridSquare;
            var button = new RadioButton
            {
                GroupName = "SettingsProfile",
                IsChecked = entry.Id == profiles.ActiveProfileId,
                Content = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = entry.Name, FontWeight = Avalonia.Media.FontWeight.SemiBold },
                        new TextBlock
                        {
                            Text = $"{callsign}  {grid}  {radio}",
                            FontSize = 11,
                            Opacity = 0.8
                        }
                    }
                }
            };
            _choices.Add((entry.Id, button));
            ProfileList.Children.Add(button);
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);

    private void OnNewClick(object? sender, RoutedEventArgs e) =>
        Close(new SwitchSettingsProfileResult(null, OpenNew: true, OpenManage: false));

    private void OnManageClick(object? sender, RoutedEventArgs e) =>
        Close(new SwitchSettingsProfileResult(null, OpenNew: false, OpenManage: true));

    private void OnSwitchClick(object? sender, RoutedEventArgs e)
    {
        var selected = _choices.FirstOrDefault(c => c.Button.IsChecked == true);
        Close(new SwitchSettingsProfileResult(selected.Id, OpenNew: false, OpenManage: false));
    }
}
