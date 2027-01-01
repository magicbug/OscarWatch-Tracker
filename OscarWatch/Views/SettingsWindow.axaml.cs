using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using OscarWatch.Localization;
using OscarWatch.ViewModels;

namespace OscarWatch.Views;

public partial class SettingsWindow : Window
{
    private sealed record NavEntry(
        string Key,
        string Group,
        string Title,
        string Keywords,
        Func<SettingsWindow, Button> GetNavButton,
        Func<SettingsWindow, Control> GetSection);

    private static readonly NavEntry[] NavEntries =
    [
        new("Station", "Station", "Location & Identity",
            "station home profile display name callsign latitude longitude grid maidenhead altitude horizon mask",
            w => w.NavBtnStation, w => w.SectionStation),
        new("Gps", "Station", "GPS & Time",
            "gps gpsd nmea serial com port baud fix location altitude time tracking ft4 satellites",
            w => w.NavBtnGps, w => w.SectionGps),
        new("Appearance", "App", "Appearance & Map",
            "appearance theme dark light ui scale language clock 12h 24h utc local map style basemap footprint opacity outline greyline multitrack centre longitude",
            w => w.NavBtnAppearance, w => w.SectionAppearance),
        new("Profiles", "App", "Updates & Profiles",
            "updates check version profile new clone rename delete manage switch",
            w => w.NavBtnProfiles, w => w.SectionProfiles),
        new("Radio", "Hardware", "Radio (CAT)",
            "radio rig cat icom kenwood yaesu hamlib rigctld com port baud transverter doppler dual radio ptt",
            w => w.NavBtnRadio, w => w.SectionRadio),
        new("Rotator", "Hardware", "Rotator",
            "rotator azimuth elevation park end stop reverse smart keyhole flip slew offset spid gs232 rotctld tcp serial",
            w => w.NavBtnRotator, w => w.SectionRotator),
        new("Recording", "Hardware", "Recording",
            "recording audio wav mp3 opus ffmpeg input device folder elevation auto record",
            w => w.NavBtnRecording, w => w.SectionRecording),
        new("Tle", "Satellites & Passes", "TLE & Orbital Data",
            "tle celestrak orbital elements url local file auto update element age warning days",
            w => w.NavBtnTle, w => w.SectionTle),
        new("Tracking", "Satellites & Passes", "Pass Tracking",
            "tracking minimum elevation pass prediction window hours duration transponder database check",
            w => w.NavBtnTracking, w => w.SectionTracking),
        new("Moon", "Satellites & Passes", "Moon (EME)",
            "moon eme map passes elevation limit horizon mask solar flux sfi ionosphere",
            w => w.NavBtnMoon, w => w.SectionMoon),
        new("Voice", "Operating & Alerts", "Voice & Pass Alerts",
            "voice speech announcements elevation scheduled pass alerts reminders lead minutes sound popup",
            w => w.NavBtnVoice, w => w.SectionVoice),
        new("RemoteControl", "Operating & Alerts", "Remote Operation",
            "remote link server api web port lan token remote control voice audio ptt gain level monitor safety",
            w => w.NavBtnRemote, w => w.SectionRemote),
        new("Logbooks", "Services", "Logbooks & Callsigns",
            "cloudlog logbook rove grids radio name qrz hamqth callsign lookup api key username password",
            w => w.NavBtnLogbooks, w => w.SectionLogbooks),
        new("Community", "Services", "Community & Links",
            "hams.at roves activations satellite status community report satellite link json feed port lan",
            w => w.NavBtnCommunity, w => w.SectionCommunity),
    ];

    private string _activeSectionKey = "Station";

    /// <summary>True after Save or a profile switch. False after Cancel. Null if the window is closed with the title-bar button.</summary>
    public bool? CloseResult { get; private set; }

    public SettingsWindow()
    {
        InitializeComponent();
        SelectSection("Station");
    }

    public void CloseWithResult(bool saved)
    {
        CloseResult = saved;
        Close();
    }

    public void SelectTabByTag(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return;

        var normalized = tag.Trim().ToLowerInvariant() switch
        {
            "station" => "Station",
            "gps" => "Gps",
            "radio" => "Radio",
            "rotator" => "Rotator",
            "recording" => "Recording",
            "tle" => "Tle",
            "tracking" => "Tracking",
            "moon" => "Moon",
            "voice" => "Voice",
            "remotecontrol" or "remote" or "remotelink" => "RemoteControl",
            "integrations" or "logbooks" or "cloudlog" or "qrz" or "hamqth" => "Logbooks",
            "community" or "hamsat" or "satellitestatus" or "satellitelink" => "Community",
            "appearance" => "Appearance",
            "profiles" or "updates" => "Profiles",
            _ => "Station"
        };

        SelectSection(normalized);
    }

    private void SelectSection(string key)
    {
        _activeSectionKey = key;

        if (SectionSearchResults is not null)
            SectionSearchResults.IsVisible = false;

        foreach (var entry in NavEntries)
        {
            var isMatch = string.Equals(entry.Key, key, StringComparison.OrdinalIgnoreCase);
            var btn = entry.GetNavButton(this);
            var sec = entry.GetSection(this);
            if (btn is not null)
                btn.Classes.Set("active", isMatch);
            if (sec is not null)
                sec.IsVisible = isMatch;
        }

        if (SettingsContentScrollViewer is not null)
            SettingsContentScrollViewer.Offset = new Vector(0, 0);

        if (DataContext is SettingsViewModel vm)
        {
            if (string.Equals(key, "Recording", StringComparison.OrdinalIgnoreCase))
                vm.OnRecordingTabSelected();
            else if (string.Equals(key, "RemoteControl", StringComparison.OrdinalIgnoreCase))
                vm.OnRemoteControlTabSelected();
        }
    }

    private void OnNavItemClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string key })
            return;

        if (!string.IsNullOrEmpty(SettingsSearchBox?.Text))
        {
            SettingsSearchBox.Text = "";
            RestoreAllNavVisibility();
        }

        SelectSection(key);
    }

    private void OnSettingsSearchTextChanged(object? sender, TextChangedEventArgs e)
    {
        var query = (SettingsSearchBox?.Text ?? "").Trim();
        if (ClearSearchButton is not null)
            ClearSearchButton.IsVisible = query.Length > 0;

        if (query.Length == 0)
        {
            RestoreAllNavVisibility();
            SelectSection(_activeSectionKey);
            return;
        }

        var tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var matches = new List<NavEntry>();

        foreach (var entry in NavEntries)
        {
            var haystack = $"{entry.Title} {entry.Group} {entry.Keywords}";
            var isMatch = tokens.All(t => haystack.Contains(t, StringComparison.OrdinalIgnoreCase));
            entry.GetNavButton(this).IsVisible = isMatch;
            entry.GetSection(this).IsVisible = false;
            if (isMatch)
                matches.Add(entry);
        }

        UpdateGroupHeaderVisibility();
        ShowSearchResults(query, matches);
    }

    private void OnClearSearchClick(object? sender, RoutedEventArgs e)
    {
        if (SettingsSearchBox is not null)
        {
            SettingsSearchBox.Text = "";
            SettingsSearchBox.Focus();
        }
    }

    private void RestoreAllNavVisibility()
    {
        foreach (var entry in NavEntries)
            entry.GetNavButton(this).IsVisible = true;

        UpdateGroupHeaderVisibility();
    }

    private void UpdateGroupHeaderVisibility()
    {
        NavGroupStation.IsVisible = NavBtnStation.IsVisible || NavBtnGps.IsVisible;
        NavGroupHardware.IsVisible = NavBtnRadio.IsVisible || NavBtnRotator.IsVisible || NavBtnRecording.IsVisible;
        NavGroupSatellites.IsVisible = NavBtnTle.IsVisible || NavBtnTracking.IsVisible || NavBtnMoon.IsVisible;
        NavGroupOperating.IsVisible = NavBtnVoice.IsVisible || NavBtnRemote.IsVisible;
        NavGroupServices.IsVisible = NavBtnLogbooks.IsVisible || NavBtnCommunity.IsVisible;
        NavGroupApp.IsVisible = NavBtnAppearance.IsVisible || NavBtnProfiles.IsVisible;
    }

    private void ShowSearchResults(string query, List<NavEntry> matches)
    {
        if (SectionSearchResults is null || SearchResultsList is null || SearchResultsTitle is null)
            return;

        SectionSearchResults.IsVisible = true;
        SearchResultsTitle.Text = $"Search results for \"{query}\"";
        SearchResultsList.Children.Clear();

        if (matches.Count == 0)
        {
            SearchResultsList.Children.Add(new TextBlock
            {
                Text = "No matching settings sections found. Try keywords like GPS, QRZ, Rotator, Park, Doppler, Theme, or PTT.",
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0)
            });
            return;
        }

        foreach (var match in matches)
        {
            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = 12
            };

            var info = new StackPanel { Spacing = 2 };
            info.Children.Add(new TextBlock
            {
                Text = $"{match.Title}  ·  {match.Group}",
                FontSize = 14,
                FontWeight = FontWeight.SemiBold
            });
            info.Children.Add(new TextBlock
            {
                Text = match.Keywords,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Opacity = 0.85
            });
            Grid.SetColumn(info, 0);
            grid.Children.Add(info);

            var openLabel = new TextBlock
            {
                Text = "Open →",
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(openLabel, 1);
            grid.Children.Add(openLabel);

            var btn = new Button
            {
                Content = grid,
                Tag = match.Key
            };
            btn.Classes.Add("settings-search-hit");
            btn.Click += OnNavItemClick;
            SearchResultsList.Children.Add(btn);
        }

        if (SettingsContentScrollViewer is not null)
            SettingsContentScrollViewer.Offset = new Vector(0, 0);
    }

    private async void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button)
            button.IsEnabled = false;

        try
        {
            TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();

            if (DataContext is SettingsViewModel vm)
                await vm.SaveAsync();

            CloseWithResult(true);
        }
        catch (Exception ex)
        {
            if (sender is Button btn)
                btn.IsEnabled = true;

            await new Window
            {
                Title = LocalizationService.Instance.Get("Settings.SaveFailed.Title"),
                Width = 400,
                Height = 160,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = new TextBlock
                {
                    Text = ex.Message,
                    Margin = new Thickness(16),
                    TextWrapping = TextWrapping.Wrap
                }
            }.ShowDialog(this);
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            vm.StopRemoteVoiceTests();
        CloseWithResult(false);
    }

    private async void OnProfileSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm)
            return;
        if (await vm.TrySwitchSelectedProfileAsync(this).ConfigureAwait(true))
            CloseWithResult(true);
    }

    private async void OnNewProfileClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            await vm.CreateProfileAsync(this, clonePreferred: false).ConfigureAwait(true);
    }

    private async void OnCloneProfileClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            await vm.CreateProfileAsync(this, clonePreferred: true).ConfigureAwait(true);
    }

    private async void OnRenameProfileClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            await vm.RenameActiveProfileAsync(this).ConfigureAwait(true);
    }

    private async void OnDeleteProfileClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            await vm.DeleteActiveProfileAsync(this).ConfigureAwait(true);
    }

    private async void OnManageProfilesClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            await vm.ManageProfilesAsync(this).ConfigureAwait(true);
    }

    private async void OnEditHorizonMaskClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm)
            return;

        var window = new HorizonMaskEditorWindow
        {
            DataContext = vm
        };
        await window.ShowDialog(this);
    }

    private async void OnBrowseRecordingFolderClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            await vm.BrowseRecordingOutputFolderAsync(this).ConfigureAwait(true);
    }

    private async void OnBrowseTleFileClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            await vm.BrowseTleLocalFileAsync(this).ConfigureAwait(true);
    }

    private async void OnTestHamsAtClick(object? sender, RoutedEventArgs e)
    {
        var testButton = sender as Button;
        if (testButton is not null)
            testButton.IsEnabled = false;

        try
        {
            TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();

            if (DataContext is SettingsViewModel vm)
                await vm.TestHamsAtAsync().ConfigureAwait(true);
        }
        finally
        {
            if (testButton is not null)
                testButton.IsEnabled = true;
        }
    }

    private async void OnTestSatelliteStatusClick(object? sender, RoutedEventArgs e)
    {
        var testButton = sender as Button;
        if (testButton is not null)
            testButton.IsEnabled = false;

        try
        {
            TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();

            if (DataContext is SettingsViewModel vm)
                await vm.TestSatelliteStatusAsync().ConfigureAwait(true);
        }
        finally
        {
            if (testButton is not null)
                testButton.IsEnabled = true;
        }
    }

    private async void OnTestQrzClick(object? sender, RoutedEventArgs e)
    {
        var testButton = sender as Button;
        if (testButton is not null)
            testButton.IsEnabled = false;

        try
        {
            TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();

            if (DataContext is SettingsViewModel vm)
                await vm.TestQrzAsync().ConfigureAwait(true);
        }
        finally
        {
            if (testButton is not null)
                testButton.IsEnabled = true;
        }
    }

    private async void OnTestHamQthClick(object? sender, RoutedEventArgs e)
    {
        var testButton = sender as Button;
        if (testButton is not null)
            testButton.IsEnabled = false;

        try
        {
            TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();

            if (DataContext is SettingsViewModel vm)
                await vm.TestHamQthAsync().ConfigureAwait(true);
        }
        finally
        {
            if (testButton is not null)
                testButton.IsEnabled = true;
        }
    }

    private async void OnTestCloudlogClick(object? sender, RoutedEventArgs e)
    {
        var testButton = sender as Button;
        if (testButton is not null)
            testButton.IsEnabled = false;

        try
        {
            TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();

            if (DataContext is SettingsViewModel vm)
                await vm.TestCloudlogAsync().ConfigureAwait(true);
        }
        finally
        {
            if (testButton is not null)
                testButton.IsEnabled = true;
        }
    }

    private async void OnTestSatelliteLinkClick(object? sender, RoutedEventArgs e)
    {
        var testButton = sender as Button;
        if (testButton is not null)
            testButton.IsEnabled = false;

        try
        {
            TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();

            if (DataContext is SettingsViewModel vm)
                await vm.TestSatelliteLinkAsync().ConfigureAwait(true);
        }
        finally
        {
            if (testButton is not null)
                testButton.IsEnabled = true;
        }
    }

    private void OnOpenSatelliteLinkHelpClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            vm.OpenSatelliteLinkHelp();
    }

    private async void OnTestRemoteLinkClick(object? sender, RoutedEventArgs e)
    {
        var testButton = sender as Button;
        if (testButton is not null)
            testButton.IsEnabled = false;

        try
        {
            TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();

            if (DataContext is SettingsViewModel vm)
                await vm.TestRemoteLinkAsync().ConfigureAwait(true);
        }
        finally
        {
            if (testButton is not null)
                testButton.IsEnabled = true;
        }
    }

    private async void OnCopyRemoteLinkTokenClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm)
            return;

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
            await clipboard.SetTextAsync(vm.RemoteLinkToken ?? "");
    }

    private void OnRegenerateRemoteLinkTokenClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            vm.RegenerateRemoteLinkToken();
    }

    private void OnOpenRemoteLinkHelpClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            vm.OpenRemoteLinkHelp();
    }
}
