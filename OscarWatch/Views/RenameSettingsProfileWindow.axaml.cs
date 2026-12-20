using Avalonia.Controls;
using Avalonia.Interactivity;
using OscarWatch.Core.Services;
using OscarWatch.Localization;

namespace OscarWatch.Views;

public partial class RenameSettingsProfileWindow : Window
{
    private readonly ISettingsProfileService _profiles;
    private readonly ILocalizationService _l;
    private readonly string _profileId;

    public RenameSettingsProfileWindow()
        : this(null!, LocalizationService.Instance, "", "")
    {
    }

    public RenameSettingsProfileWindow(
        ISettingsProfileService profiles,
        ILocalizationService localization,
        string profileId,
        string currentName)
    {
        _profiles = profiles;
        _l = localization;
        _profileId = profileId;
        InitializeComponent();
        NameBox.Text = currentName;
        Opened += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private void OnRenameClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            _profiles.Rename(_profileId, NameBox.Text ?? "");
            Close(true);
        }
        catch (SettingsProfileException ex)
        {
            ErrorText.Text = SettingsProfileUi.LocalizeError(ex, _l);
            ErrorText.IsVisible = true;
        }
        catch (Exception ex)
        {
            ErrorText.Text = ex.Message;
            ErrorText.IsVisible = true;
        }
    }
}
