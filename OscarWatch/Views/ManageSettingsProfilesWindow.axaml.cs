using Avalonia.Controls;
using Avalonia.Interactivity;
using OscarWatch.Core.Services;
using OscarWatch.Localization;
using OscarWatch.Services;

namespace OscarWatch.Views;

public sealed record ManageSettingsProfilesResult(string? SwitchToProfileId, string? DeleteAfterSwitchId = null);

public sealed record ManageSettingsProfileRow(string Id, string Name, string Callsign, string GridSquare, string Radio);

public partial class ManageSettingsProfilesWindow : Window
{
    private readonly ISettingsProfileService _profiles;
    private readonly ILocalizationService _l;

    public ManageSettingsProfilesWindow()
        : this(null!, LocalizationService.Instance)
    {
    }

    public ManageSettingsProfilesWindow(ISettingsProfileService profiles, ILocalizationService localization)
    {
        _profiles = profiles;
        _l = localization;
        InitializeComponent();
        Reload();
    }

    private void Reload()
    {
        var rows = new List<ManageSettingsProfileRow>();
        if (_profiles is null)
        {
            ProfileList.ItemsSource = rows;
            return;
        }

        foreach (var entry in _profiles.Profiles)
        {
            var summary = _profiles.GetSummary(entry.Id);
            var radio = summary.RadioLabel == "none" ? _l.Get("Profiles.Radio.None") : summary.RadioLabel;
            var callsign = string.IsNullOrWhiteSpace(summary.Callsign) ? "-" : summary.Callsign;
            var grid = string.IsNullOrWhiteSpace(summary.GridSquare) ? "-" : summary.GridSquare;
            var name = entry.Id == _profiles.ActiveProfileId
                ? entry.Name + " (" + _l.Get("Profiles.Manage.Active") + ")"
                : entry.Name;
            rows.Add(new ManageSettingsProfileRow(entry.Id, name, callsign, grid, radio));
        }

        ProfileList.ItemsSource = rows;
        ProfileList.SelectedItem = rows.FirstOrDefault(row => row.Id == _profiles.ActiveProfileId)
            ?? rows.FirstOrDefault();
        ErrorText.IsVisible = false;
    }

    private string? SelectedId =>
        ProfileList.SelectedItem is ManageSettingsProfileRow row ? row.Id : null;

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close(new ManageSettingsProfilesResult(null));

    private async void OnNewClick(object? sender, RoutedEventArgs e) =>
        await CreateAsync(clonePreferred: false);

    private async void OnCloneClick(object? sender, RoutedEventArgs e) =>
        await CreateAsync(clonePreferred: true);

    private async Task CreateAsync(bool clonePreferred)
    {
        var created = await new NewSettingsProfileWindow(_profiles, _l, SelectedId ?? _profiles.ActiveProfileId, clonePreferred)
            .ShowDialog<NewSettingsProfileResult?>(this);
        if (created is null)
            return;

        if (created.SwitchAfterCreate)
            Close(new ManageSettingsProfilesResult(created.ProfileId));
        else
            Reload();
    }

    private async void OnRenameClick(object? sender, RoutedEventArgs e)
    {
        if (SelectedId is not { } id)
            return;

        var current = _profiles.Profiles.First(p => p.Id == id);
        var renamed = await new RenameSettingsProfileWindow(_profiles, _l, id, current.Name)
            .ShowDialog<bool>(this);
        if (renamed)
            Reload();
    }

    private async void OnDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (SelectedId is not { } id)
            return;

        try
        {
            var name = _profiles.Profiles.First(p => p.Id == id).Name;
            if (id == _profiles.ActiveProfileId)
            {
                if (_profiles.Profiles.Count <= 1)
                {
                    ShowError(_l.Get("Profiles.Error.LastProfile"));
                    return;
                }

                var fallback = _profiles.Profiles.First(p => p.Id != id);
                if (!await SimpleConfirmDialog.ShowAsync(
                        this,
                        _l.Get("Profiles.Delete.Title"),
                        _l.Get("Profiles.Delete.ActiveMessage", name, fallback.Name)))
                    return;

                Close(new ManageSettingsProfilesResult(fallback.Id, id));
                return;
            }

            if (!await SimpleConfirmDialog.ShowAsync(
                    this,
                    _l.Get("Profiles.Delete.Title"),
                    _l.Get("Profiles.Delete.Message", name)))
                return;

            _profiles.Delete(id);
            Reload();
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

    private void OnSwitchClick(object? sender, RoutedEventArgs e)
    {
        if (SelectedId is not { } id)
            return;
        Close(new ManageSettingsProfilesResult(id));
    }

    private void OnOpenWindowClick(object? sender, RoutedEventArgs e)
    {
        if (SelectedId is not { } id)
            return;

        if (id == _profiles.ActiveProfileId)
        {
            ShowError(_l.Get("Profiles.Error.InUse"));
            return;
        }

        var name = _profiles.Profiles.First(p => p.Id == id).Name;
        if (AppLaunch.IsProfileOpenElsewhere(id))
        {
            ShowError(_l.Get("Profiles.Error.InUse"));
            return;
        }

        AppLaunch.OpenProfileWindow(name);
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }
}
