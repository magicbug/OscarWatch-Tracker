using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using OscarWatch.Localization;
using OscarWatch.ViewModels;

namespace OscarWatch.Views;

public partial class SettingsWindow : Window
{
    /// <summary>True after Save or a profile switch. False after Cancel. Null if the window is closed with the title-bar button.</summary>
    public bool? CloseResult { get; private set; }

    public SettingsWindow()
    {
        InitializeComponent();
    }

    public void CloseWithResult(bool saved)
    {
        CloseResult = saved;
        Close();
    }

    public void SelectTabByTag(string tag)
    {
        if (SettingsTabControl?.Items is null)
            return;

        foreach (var item in SettingsTabControl.Items)
        {
            if (item is TabItem tab && string.Equals(tab.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                SettingsTabControl.SelectedItem = tab;
                return;
            }
        }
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

    private void OnSettingsTabSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm)
            return;

        if ((SettingsTabControl.SelectedItem as TabItem)?.Tag as string == "Recording")
            vm.OnRecordingTabSelected();
        if ((SettingsTabControl.SelectedItem as TabItem)?.Tag as string == "RemoteControl")
            vm.OnRemoteControlTabSelected();
    }

    private void OnIntegrationsSectionNavSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (IntegrationsSectionNav is null)
            return;

        var tag = (IntegrationsSectionNav.SelectedItem as ListBoxItem)?.Tag as string;
        HamsAtIntegrationSection.IsVisible = tag == "HamsAtIntegrationSection";
        SatelliteStatusIntegrationSection.IsVisible = tag == "SatelliteStatusIntegrationSection";
        CloudlogIntegrationSection.IsVisible = tag == "CloudlogIntegrationSection";
        QrzIntegrationSection.IsVisible = tag == "QrzIntegrationSection";
        HamQthIntegrationSection.IsVisible = tag == "HamQthIntegrationSection";
        GpsIntegrationSection.IsVisible = tag == "GpsIntegrationSection";
        SatelliteLinkIntegrationSection.IsVisible = tag == "SatelliteLinkIntegrationSection";
        RemoteLinkIntegrationSection.IsVisible = tag == "RemoteLinkIntegrationSection";

        if (IntegrationsContentScrollViewer is not null)
            IntegrationsContentScrollViewer.Offset = new Vector(0, 0);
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
