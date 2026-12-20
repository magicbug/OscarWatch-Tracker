using Avalonia.Controls;
using Avalonia.Interactivity;
using OscarWatch.Core.Models;
using OscarWatch.Core.Services;
using OscarWatch.Localization;

namespace OscarWatch.Views;

public sealed record NewSettingsProfileResult(string ProfileId, bool SwitchAfterCreate);

public partial class NewSettingsProfileWindow : Window
{
    private readonly ISettingsProfileService _profiles;
    private readonly ILocalizationService _l;
    private readonly List<SettingsProfileEntry> _sources;

    public NewSettingsProfileWindow()
        : this(null!, LocalizationService.Instance, null, clonePreferred: true)
    {
    }

    public NewSettingsProfileWindow(
        ISettingsProfileService profiles,
        ILocalizationService localization,
        string? preferredCloneSourceId,
        bool clonePreferred)
    {
        _profiles = profiles;
        _l = localization;
        InitializeComponent();
        _sources = profiles?.Profiles.ToList() ?? [];
        CloneSourceBox.ItemsSource = _sources.Select(p => p.Name).ToList();
        var selected = _sources.FindIndex(p => p.Id == preferredCloneSourceId);
        CloneSourceBox.SelectedIndex = selected >= 0 ? selected : 0;
        FreshRadio.IsChecked = !clonePreferred;
        CloneRadio.IsChecked = clonePreferred;
        CloneSourceBox.IsEnabled = clonePreferred;
        Opened += (_, _) => NameBox.Focus();
    }

    private void OnStartFromChanged(object? sender, RoutedEventArgs e) =>
        CloneSourceBox.IsEnabled = CloneRadio.IsChecked == true;

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);

    private void OnCreateClick(object? sender, RoutedEventArgs e) => TryCreate(switchAfterCreate: false);

    private void OnCreateAndSwitchClick(object? sender, RoutedEventArgs e) => TryCreate(switchAfterCreate: true);

    private void TryCreate(bool switchAfterCreate)
    {
        try
        {
            var name = NameBox.Text ?? "";
            string id;
            if (CloneRadio.IsChecked == true)
            {
                var index = CloneSourceBox.SelectedIndex;
                if (index < 0 || index >= _sources.Count)
                    throw new SettingsProfileException(SettingsProfileError.NotFound, "That profile was not found.");
                id = _profiles.Clone(_sources[index].Id, name);
            }
            else
            {
                id = _profiles.CreateFresh(name);
            }

            Close(new NewSettingsProfileResult(id, switchAfterCreate));
        }
        catch (SettingsProfileException ex)
        {
            ShowError(SettingsProfileUi.LocalizeError(ex, _l));
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }
}
