using OscarWatch.Core.Services;
using OscarWatch.Localization;
using OscarWatch.ViewModels;

namespace OscarWatch.Tests;

public sealed class SetupWizardTests
{
    [Theory]
    [InlineData("https://oscarwatch.org", "/register", "https://oscarwatch.org/register")]
    [InlineData("https://oscarwatch.org/", "/settings/api-tokens", "https://oscarwatch.org/settings/api-tokens")]
    [InlineData("https://staging.oscarwatch.org/subpath", "/register", "https://staging.oscarwatch.org/register")]
    [InlineData("", "/register", "https://oscarwatch.org/register")]
    [InlineData("not a url", "/settings/api-tokens", "https://oscarwatch.org/settings/api-tokens")]
    [InlineData("javascript:alert(1)", "/register", "https://oscarwatch.org/register")]
    public void BuildOscarWatchPageUrl_normalizes_and_validates_base_url(
        string baseUrl,
        string path,
        string expected)
    {
        Assert.Equal(expected, SetupWizardViewModel.BuildOscarWatchPageUrl(baseUrl, path));
    }

    [Fact]
    public void Navigation_walks_all_four_steps_and_updates_progress()
    {
        using var _ = TestUiCulture.Apply(LocalizationCulture.DefaultLanguage);
        var settingsService = new SettingsRecordingDevicesTests.TestSettingsService();
        var settingsVm = SettingsRecordingDevicesTests.CreateViewModel(
            new SettingsRecordingDevicesTests.CountingAudioRecordingService(),
            settingsService);
        using var wizard = new SetupWizardViewModel(settingsService, settingsVm, LocalizationService.Instance);

        Assert.Equal(SetupWizardViewModel.StepStation, wizard.CurrentStepIndex);
        Assert.True(wizard.IsStepStation);
        Assert.False(wizard.CanGoBack);
        Assert.False(wizard.IsLastStep);
        Assert.Equal(25.0, wizard.ProgressValue, 3);

        wizard.NextCommand.Execute(null);
        Assert.Equal(SetupWizardViewModel.StepRadio, wizard.CurrentStepIndex);
        Assert.True(wizard.IsStepRadio);
        Assert.True(wizard.CanGoBack);
        Assert.Equal(50.0, wizard.ProgressValue, 3);

        wizard.NextCommand.Execute(null);
        Assert.Equal(SetupWizardViewModel.StepRotator, wizard.CurrentStepIndex);
        Assert.True(wizard.IsStepRotator);
        Assert.Equal(75.0, wizard.ProgressValue, 3);

        wizard.NextCommand.Execute(null);
        Assert.Equal(SetupWizardViewModel.StepOscarWatch, wizard.CurrentStepIndex);
        Assert.True(wizard.IsStepOscarWatch);
        Assert.True(wizard.IsLastStep);
        Assert.False(wizard.NextCommand.CanExecute(null));
        Assert.Equal(100.0, wizard.ProgressValue, 3);

        wizard.BackCommand.Execute(null);
        Assert.Equal(SetupWizardViewModel.StepRotator, wizard.CurrentStepIndex);

        wizard.GoToStepCommand.Execute("0");
        Assert.Equal(SetupWizardViewModel.StepStation, wizard.CurrentStepIndex);
    }

    [Fact]
    public void Radio_mode_toggles_between_single_and_dual_radio_views()
    {
        using var _ = TestUiCulture.Apply(LocalizationCulture.DefaultLanguage);
        var settingsService = new SettingsRecordingDevicesTests.TestSettingsService();
        var settingsVm = SettingsRecordingDevicesTests.CreateViewModel(
            new SettingsRecordingDevicesTests.CountingAudioRecordingService(),
            settingsService);
        using var wizard = new SetupWizardViewModel(settingsService, settingsVm, LocalizationService.Instance);

        Assert.False(wizard.ShowRadioWizardConfig);
        Assert.False(wizard.ShowSingleRadioWizardFields);
        Assert.False(wizard.ShowDualRadioWizardFields);

        wizard.Settings.RigEnabled = true;
        Assert.True(wizard.ShowRadioWizardConfig);
        Assert.True(wizard.ShowSingleRadioWizardFields);
        Assert.False(wizard.ShowDualRadioWizardFields);

        wizard.Settings.DualRadioEnabled = true;
        Assert.True(wizard.ShowRadioWizardConfig);
        Assert.False(wizard.ShowSingleRadioWizardFields);
        Assert.True(wizard.ShowDualRadioWizardFields);

        wizard.Settings.RigEnabled = false;
        Assert.False(wizard.ShowRadioWizardConfig);
        Assert.False(wizard.ShowSingleRadioWizardFields);
        Assert.False(wizard.ShowDualRadioWizardFields);
    }

    [Fact]
    public void Open_account_and_token_commands_launch_expected_urls_and_report_errors()
    {
        using var _ = TestUiCulture.Apply(LocalizationCulture.DefaultLanguage);
        var settingsService = new SettingsRecordingDevicesTests.TestSettingsService();
        var settingsVm = SettingsRecordingDevicesTests.CreateViewModel(
            new SettingsRecordingDevicesTests.CountingAudioRecordingService(),
            settingsService);

        var opened = new List<string>();
        var shouldSucceed = true;
        using var wizard = new SetupWizardViewModel(
            settingsService,
            settingsVm,
            LocalizationService.Instance,
            url =>
            {
                opened.Add(url);
                return shouldSucceed;
            });

        wizard.OpenRegisterPageCommand.Execute(null);
        wizard.OpenApiTokensPageCommand.Execute(null);

        Assert.Equal(
            ["https://oscarwatch.org/register", "https://oscarwatch.org/settings/api-tokens"],
            opened);
        Assert.False(wizard.HasError);

        shouldSucceed = false;
        wizard.OpenRegisterPageCommand.Execute(null);
        Assert.True(wizard.HasError);
        Assert.Contains("https://oscarwatch.org/register", wizard.ErrorText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MarkCompletedWithoutOverwritingAsync_sets_completed_flag_without_overwriting_station()
    {
        var path = Path.Combine(Path.GetTempPath(), $"oscarwatch-wizard-skip-{Guid.NewGuid():N}.json");
        try
        {
            var settingsService = new SettingsService(path);
            settingsService.Load();
            Assert.False(settingsService.Current.SetupWizardCompleted);

            var settingsVm = SettingsRecordingDevicesTests.CreateViewModel(
                new SettingsRecordingDevicesTests.CountingAudioRecordingService(),
                settingsService);
            settingsVm.Callsign = "MM9SQL";

            using var wizard = new SetupWizardViewModel(settingsService, settingsVm, LocalizationService.Instance);
            await wizard.MarkCompletedWithoutOverwritingAsync();

            var reloaded = new SettingsService(path);
            reloaded.Load();
            Assert.True(reloaded.Current.SetupWizardCompleted);
            Assert.Equal("", reloaded.Current.GroundStation.Callsign);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
            if (File.Exists(path + ".bak"))
                File.Delete(path + ".bak");
        }
    }
}
