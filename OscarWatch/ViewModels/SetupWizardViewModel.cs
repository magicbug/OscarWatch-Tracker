using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OscarWatch.Core.Services;
using OscarWatch.Localization;

namespace OscarWatch.ViewModels;

public partial class SetupWizardViewModel : ViewModelBase, IDisposable
{
    public const int StepStation = 0;
    public const int StepRadio = 1;
    public const int StepRotator = 2;
    public const int StepOscarWatch = 3;
    public const int TotalSteps = 4;

    public const string DefaultOscarWatchBaseUrl = "https://oscarwatch.org";
    public const string RegisterPath = "/register";
    public const string ApiTokensPath = "/settings/api-tokens";

    private readonly ISettingsService _settingsService;
    private readonly ILocalizationService _l;
    private readonly Func<string, bool> _openUrl;
    private bool _disposed;

    public SettingsViewModel Settings { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStepStation))]
    [NotifyPropertyChangedFor(nameof(IsStepRadio))]
    [NotifyPropertyChangedFor(nameof(IsStepRotator))]
    [NotifyPropertyChangedFor(nameof(IsStepOscarWatch))]
    [NotifyPropertyChangedFor(nameof(IsStepStationDone))]
    [NotifyPropertyChangedFor(nameof(IsStepRadioDone))]
    [NotifyPropertyChangedFor(nameof(IsStepRotatorDone))]
    [NotifyPropertyChangedFor(nameof(IsCurrentStepOptional))]
    [NotifyPropertyChangedFor(nameof(CanGoBack))]
    [NotifyPropertyChangedFor(nameof(IsLastStep))]
    [NotifyPropertyChangedFor(nameof(StepIndicatorText))]
    [NotifyPropertyChangedFor(nameof(StepTitle))]
    [NotifyPropertyChangedFor(nameof(StepSubtitle))]
    [NotifyPropertyChangedFor(nameof(ProgressValue))]
    [NotifyCanExecuteChangedFor(nameof(BackCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    private int _currentStepIndex = StepStation;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _errorText = "";

    [ObservableProperty]
    private bool _isBusy;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    public bool IsStepStation => CurrentStepIndex == StepStation;
    public bool IsStepRadio => CurrentStepIndex == StepRadio;
    public bool IsStepRotator => CurrentStepIndex == StepRotator;
    public bool IsStepOscarWatch => CurrentStepIndex == StepOscarWatch;

    public bool IsStepStationDone => CurrentStepIndex > StepStation;
    public bool IsStepRadioDone => CurrentStepIndex > StepRadio;
    public bool IsStepRotatorDone => CurrentStepIndex > StepRotator;
    public bool IsCurrentStepOptional => CurrentStepIndex > StepStation;

    public string SummaryQthText
    {
        get
        {
            var id = !string.IsNullOrWhiteSpace(Settings.Callsign)
                ? Settings.Callsign.Trim().ToUpperInvariant()
                : Settings.DisplayName?.Trim();
            var grid = Settings.GridSquare?.Trim().ToUpperInvariant();
            if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(grid))
                return $"{id} · {grid}";
            if (!string.IsNullOrWhiteSpace(id))
                return id;
            if (!string.IsNullOrWhiteSpace(grid))
                return grid;
            return "Not set";
        }
    }

    public string SummaryRadioText => Settings.RigEnabled ? "CAT Enabled" : "Manual / Handheld";
    public bool IsSummaryRadioConfigured => Settings.RigEnabled;

    public string SummaryRotatorText => Settings.RotatorEnabled
        ? (Settings.SelectedRotatorTypeChoice?.Label ?? "Enabled")
        : "Hand-pointed";
    public bool IsSummaryRotatorConfigured => Settings.RotatorEnabled;

    public string SummaryOscarWatchText => Settings.SatelliteStatusEnabled ? "Enabled" : "Not linked";
    public bool IsSummaryOscarWatchConfigured => Settings.SatelliteStatusEnabled;

    public bool CanGoBack => CurrentStepIndex > StepStation;
    public bool IsLastStep => CurrentStepIndex == StepOscarWatch;
    public double ProgressValue => (CurrentStepIndex + 1) * 100.0 / TotalSteps;

    public bool ShowRadioWizardConfig => Settings.RigEnabled;
    public bool ShowSingleRadioWizardFields => Settings.RigEnabled && !Settings.DualRadioEnabled;
    public bool ShowDualRadioWizardFields => Settings.RigEnabled && Settings.DualRadioEnabled;
    public bool ShowRotatorWizardFields => Settings.RotatorEnabled;

    public string StepIndicatorText => _l.Get("SetupWizard.StepIndicator", CurrentStepIndex + 1, TotalSteps);

    public string StepTitle => CurrentStepIndex switch
    {
        StepStation => _l.Get("SetupWizard.Station.Title"),
        StepRadio => _l.Get("SetupWizard.Radio.Title"),
        StepRotator => _l.Get("SetupWizard.Rotator.Title"),
        StepOscarWatch => _l.Get("SetupWizard.OscarWatch.Title"),
        _ => ""
    };

    public string StepSubtitle => CurrentStepIndex switch
    {
        StepStation => _l.Get("SetupWizard.Station.Subtitle"),
        StepRadio => _l.Get("SetupWizard.Radio.Subtitle"),
        StepRotator => _l.Get("SetupWizard.Rotator.Subtitle"),
        StepOscarWatch => _l.Get("SetupWizard.OscarWatch.Subtitle"),
        _ => ""
    };

    public SetupWizardViewModel(
        ISettingsService settingsService,
        SettingsViewModel settingsViewModel,
        ILocalizationService? localization = null,
        Func<string, bool>? openUrl = null)
    {
        _settingsService = settingsService;
        Settings = settingsViewModel;
        _l = localization ?? LocalizationService.Instance;
        _openUrl = openUrl ?? TryOpenBrowserUrl;

        Settings.PropertyChanged += OnSettingsPropertyChanged;
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsViewModel.RigEnabled) or nameof(SettingsViewModel.DualRadioEnabled))
        {
            OnPropertyChanged(nameof(ShowRadioWizardConfig));
            OnPropertyChanged(nameof(ShowSingleRadioWizardFields));
            OnPropertyChanged(nameof(ShowDualRadioWizardFields));
            OnPropertyChanged(nameof(SummaryRadioText));
            OnPropertyChanged(nameof(IsSummaryRadioConfigured));
        }
        else if (e.PropertyName is nameof(SettingsViewModel.RotatorEnabled) or nameof(SettingsViewModel.SelectedRotatorTypeChoice))
        {
            OnPropertyChanged(nameof(ShowRotatorWizardFields));
            OnPropertyChanged(nameof(SummaryRotatorText));
            OnPropertyChanged(nameof(IsSummaryRotatorConfigured));
        }
        else if (e.PropertyName is nameof(SettingsViewModel.Callsign)
                 or nameof(SettingsViewModel.DisplayName)
                 or nameof(SettingsViewModel.GridSquare))
        {
            OnPropertyChanged(nameof(SummaryQthText));
        }
        else if (e.PropertyName == nameof(SettingsViewModel.SatelliteStatusEnabled))
        {
            OnPropertyChanged(nameof(SummaryOscarWatchText));
            OnPropertyChanged(nameof(IsSummaryOscarWatchConfigured));
        }
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void Back()
    {
        ErrorText = "";
        if (CurrentStepIndex > StepStation)
            CurrentStepIndex--;
    }

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private void Next()
    {
        ErrorText = "";
        if (CurrentStepIndex < StepOscarWatch)
            CurrentStepIndex++;
    }

    private bool CanGoNext() => CurrentStepIndex < StepOscarWatch;

    [RelayCommand]
    private void GoToStep(string? indexText)
    {
        if (int.TryParse(indexText, out var idx) && idx is >= StepStation and <= StepOscarWatch)
        {
            ErrorText = "";
            CurrentStepIndex = idx;
        }
    }

    [RelayCommand]
    private void OpenRegisterPage()
    {
        ErrorText = "";
        var url = BuildOscarWatchPageUrl(Settings.SatelliteStatusBaseUrl, RegisterPath);
        if (!_openUrl(url))
            ErrorText = _l.Get("SetupWizard.OscarWatch.OpenUrlFailed", url);
    }

    [RelayCommand]
    private void OpenApiTokensPage()
    {
        ErrorText = "";
        var url = BuildOscarWatchPageUrl(Settings.SatelliteStatusBaseUrl, ApiTokensPath);
        if (!_openUrl(url))
            ErrorText = _l.Get("SetupWizard.OscarWatch.OpenUrlFailed", url);
    }

    [RelayCommand]
    private async Task TestOscarWatchConnectionAsync()
    {
        ErrorText = "";
        await Settings.TestSatelliteStatusAsync().ConfigureAwait(true);
    }

    public async Task<bool> FinishAsync()
    {
        if (IsBusy)
            return false;

        IsBusy = true;
        ErrorText = "";
        try
        {
            _settingsService.Current.SetupWizardCompleted = true;
            await Settings.SaveAsync().ConfigureAwait(true);
            return true;
        }
        catch (Exception ex)
        {
            ErrorText = ex.Message;
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task MarkCompletedWithoutOverwritingAsync()
    {
        if (!_settingsService.CanPersist)
            return;

        if (!_settingsService.Current.SetupWizardCompleted)
        {
            _settingsService.Current.SetupWizardCompleted = true;
            await _settingsService.SaveAsync().ConfigureAwait(true);
        }
    }

    public static string BuildOscarWatchPageUrl(string? baseUrl, string relativePath)
    {
        var candidate = string.IsNullOrWhiteSpace(baseUrl) ? DefaultOscarWatchBaseUrl : baseUrl.Trim();
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var baseUri)
            || (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps))
        {
            baseUri = new Uri(DefaultOscarWatchBaseUrl);
        }

        var root = baseUri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
        var path = relativePath.StartsWith('/') ? relativePath : "/" + relativePath;
        return root + path;
    }

    private static bool TryOpenBrowserUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        Settings.PropertyChanged -= OnSettingsPropertyChanged;
        Settings.Dispose();
        GC.SuppressFinalize(this);
    }
}
