using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OscarWatch.Core.Cloudlog;
using OscarWatch.Core.Models;
using OscarWatch.Core.Services;
using OscarWatch.Localization;

namespace OscarWatch.ViewModels;

public partial class LogbookSettingsViewModel : ViewModelBase
{
    private readonly ISettingsService _settings;
    private readonly ILocalizationService _l;
    private readonly IQsoLogbookRepository _repository;
    private readonly ICloudlogLookupService _lookup;
    private readonly ICloudlogQsoUploadService _upload;
    private readonly IQrzCallbookService _qrz;
    private readonly IHamQthCallbookService _hamQth;
    private readonly IWsjtxUdpBroadcastService _wsjtxUdp;
    private readonly IDxKeeperForwardService _dxKeeper;
    private readonly IN3fjpForwardService _n3fjp;
    private readonly IActiveLogbookService _activeLogbook;
    private long _logbookId;

    public LogbookSettingsViewModel(
        ISettingsService settings,
        ILocalizationService localization,
        IQsoLogbookRepository repository,
        ICloudlogLookupService lookup,
        ICloudlogQsoUploadService upload,
        IQrzCallbookService qrz,
        IHamQthCallbookService hamQth,
        IWsjtxUdpBroadcastService wsjtxUdp,
        IDxKeeperForwardService dxKeeper,
        IN3fjpForwardService n3fjp,
        IActiveLogbookService activeLogbook)
    {
        _settings = settings;
        _l = localization;
        _repository = repository;
        _lookup = lookup;
        _upload = upload;
        _qrz = qrz;
        _hamQth = hamQth;
        _wsjtxUdp = wsjtxUdp;
        _dxKeeper = dxKeeper;
        _n3fjp = n3fjp;
        _activeLogbook = activeLogbook;
    }

    public ObservableCollection<CloudlogStationProfile> StationProfiles { get; } = [];

    [ObservableProperty]
    private string _logbookName = "";

    [ObservableProperty]
    private string _cloudlogUrlSummary = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendAllToCloudlogCommand))]
    private bool _cloudlogConfigured;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendAllToCloudlogCommand))]
    private bool _isSendingAllToCloudlog;

    [ObservableProperty]
    private bool _cloudlogAutoUpload;

    [ObservableProperty]
    private CloudlogStationProfile? _selectedStationProfile;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _errorText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _statusText = "";

    [ObservableProperty]
    private bool _isLoadingProfiles;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnyCallbookEnabled))]
    private bool _qrzEnabled;

    [ObservableProperty]
    private string _qrzUsername = "";

    [ObservableProperty]
    private string _qrzPassword = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQrzStatus))]
    private string _qrzTestStatus = "";

    public bool HasQrzStatus => !string.IsNullOrWhiteSpace(QrzTestStatus);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnyCallbookEnabled))]
    private bool _hamQthEnabled;

    public bool HasAnyCallbookEnabled => QrzEnabled || HamQthEnabled;

    [ObservableProperty]
    private string _hamQthUsername = "";

    [ObservableProperty]
    private string _hamQthPassword = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHamQthStatus))]
    private string _hamQthTestStatus = "";

    public bool HasHamQthStatus => !string.IsNullOrWhiteSpace(HamQthTestStatus);

    [ObservableProperty]
    private bool _wsjtxEnabled;

    [ObservableProperty]
    private bool _wsjtxLotwSatelliteNames;

    [ObservableProperty]
    private string _wsjtxHost = WsjtxUdpSettings.DefaultHost;

    [ObservableProperty]
    private decimal? _wsjtxPort = WsjtxUdpSettings.DefaultPort;

    [ObservableProperty]
    private bool _dxKeeperEnabled;

    [ObservableProperty]
    private bool _dxKeeperLotwSatelliteNames;

    [ObservableProperty]
    private string _dxKeeperHost = DxKeeperSettings.DefaultHost;

    [ObservableProperty]
    private decimal? _dxKeeperPort = DxKeeperSettings.DefaultPort;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDxKeeperTestStatus))]
    private string _dxKeeperTestStatus = "";

    public bool HasDxKeeperTestStatus => !string.IsNullOrWhiteSpace(DxKeeperTestStatus);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DxKeeperWaitingText))]
    private int _dxKeeperWaitingCount;

    public string DxKeeperWaitingText =>
        DxKeeperWaitingCount == 0
            ? _l.Get("Logbook.Settings.DxKeeper.WaitingNone")
            : DxKeeperWaitingCount == 1
                ? _l.Get("Logbook.Settings.DxKeeper.WaitingOne")
                : _l.Get("Logbook.Settings.DxKeeper.WaitingMany", DxKeeperWaitingCount);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDxKeeperLastError))]
    private string _dxKeeperLastError = "";

    public bool HasDxKeeperLastError => !string.IsNullOrWhiteSpace(DxKeeperLastError);

    public bool CanRetryDxKeeperWaiting => DxKeeperWaitingCount > 0;

    [ObservableProperty]
    private bool _n3fjpEnabled;

    [ObservableProperty]
    private bool _n3fjpLotwSatelliteNames;

    [ObservableProperty]
    private string _n3fjpHost = N3fjpSettings.DefaultHost;

    [ObservableProperty]
    private decimal? _n3fjpPort = N3fjpSettings.DefaultPort;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasN3fjpTestStatus))]
    private string _n3fjpTestStatus = "";

    public bool HasN3fjpTestStatus => !string.IsNullOrWhiteSpace(N3fjpTestStatus);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(N3fjpWaitingText))]
    private int _n3fjpWaitingCount;

    public string N3fjpWaitingText =>
        N3fjpWaitingCount == 0
            ? _l.Get("Logbook.Settings.N3fjp.WaitingNone")
            : N3fjpWaitingCount == 1
                ? _l.Get("Logbook.Settings.N3fjp.WaitingOne")
                : _l.Get("Logbook.Settings.N3fjp.WaitingMany", N3fjpWaitingCount);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasN3fjpLastError))]
    private string _n3fjpLastError = "";

    public bool HasN3fjpLastError => !string.IsNullOrWhiteSpace(N3fjpLastError);

    public bool CanRetryN3fjpWaiting => N3fjpWaitingCount > 0;

    [ObservableProperty]
    private bool _showPotaField;

    [ObservableProperty]
    private bool _showSotaField;

    [ObservableProperty]
    private bool _showWwffField;

    [ObservableProperty]
    private bool _workedLookupActiveLogbookOnly;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusText);

    public bool CanSaveStationProfile =>
        !CloudlogAutoUpload || SelectedStationProfile is not null;

    public void LoadForLogbook(QsoLogbook logbook)
    {
        _logbookId = logbook.Id;
        LogbookName = logbook.Name;
        CloudlogAutoUpload = logbook.CloudlogAutoUpload;
        ErrorText = "";
        StatusText = "";

        var cloudlog = _settings.Current.Cloudlog;
        CloudlogConfigured = _lookup.CanUploadQsos(cloudlog);
        CloudlogUrlSummary = CloudlogConfigured
            ? CloudlogUrlHelper.NormalizeBaseUrl(cloudlog.BaseUrl)
            : _l.Get("Logbook.Settings.Cloudlog.NotConfigured");

        SelectedStationProfile = null;
        StationProfiles.Clear();

        var qrz = _settings.Current.Qrz ?? new QrzSettings();
        QrzEnabled = qrz.Enabled;
        QrzUsername = qrz.Username;
        QrzPassword = qrz.Password;
        QrzTestStatus = "";

        var hamQth = _settings.Current.HamQth ?? new HamQthSettings();
        HamQthEnabled = hamQth.Enabled;
        HamQthUsername = hamQth.Username;
        HamQthPassword = hamQth.Password;
        HamQthTestStatus = "";

        var wsjtx = _settings.Current.WsjtxUdp ?? new WsjtxUdpSettings();
        WsjtxEnabled = wsjtx.Enabled;
        WsjtxLotwSatelliteNames = wsjtx.LotwSatelliteNames;
        WsjtxHost = string.IsNullOrWhiteSpace(wsjtx.Host) ? WsjtxUdpSettings.DefaultHost : wsjtx.Host.Trim();
        WsjtxPort = WsjtxUdpSettings.IsValidPort(wsjtx.Port) ? wsjtx.Port : WsjtxUdpSettings.DefaultPort;

        var dxKeeper = _settings.Current.DxKeeper ?? new DxKeeperSettings();
        DxKeeperEnabled = dxKeeper.Enabled;
        DxKeeperLotwSatelliteNames = dxKeeper.LotwSatelliteNames;
        DxKeeperHost = string.IsNullOrWhiteSpace(dxKeeper.Host) ? DxKeeperSettings.DefaultHost : dxKeeper.Host.Trim();
        DxKeeperPort = DxKeeperSettings.IsValidPort(dxKeeper.Port) ? dxKeeper.Port : DxKeeperSettings.DefaultPort;
        DxKeeperTestStatus = "";
        RefreshDxKeeperWaiting();

        var n3fjp = _settings.Current.N3fjp ?? new N3fjpSettings();
        N3fjpEnabled = n3fjp.Enabled;
        N3fjpLotwSatelliteNames = n3fjp.LotwSatelliteNames;
        N3fjpHost = string.IsNullOrWhiteSpace(n3fjp.Host) ? N3fjpSettings.DefaultHost : n3fjp.Host.Trim();
        N3fjpPort = N3fjpSettings.IsValidPort(n3fjp.Port) ? n3fjp.Port : N3fjpSettings.DefaultPort;
        N3fjpTestStatus = "";
        RefreshN3fjpWaiting();

        var awards = _settings.Current.QsoLogbook;
        ShowPotaField = awards.ShowPotaField;
        ShowSotaField = awards.ShowSotaField;
        ShowWwffField = awards.ShowWwffField;
        WorkedLookupActiveLogbookOnly = awards.WorkedLookupActiveLogbookOnly;

        LoadCwKeyer();
    }

    public async Task LoadStationProfilesAsync()
    {
        if (IsLoadingProfiles)
            return;

        IsLoadingProfiles = true;
        ErrorText = "";
        StatusText = "";

        try
        {
            var result = await _lookup.FetchStationProfilesAsync(_settings.Current.Cloudlog).ConfigureAwait(true);
            StationProfiles.Clear();
            if (!result.Ok)
            {
                StatusText = result.ErrorMessage ?? _l.Get("Logbook.Settings.Cloudlog.LoadProfilesFailed");
                return;
            }

            foreach (var profile in result.Profiles)
                StationProfiles.Add(profile);

            var logbook = await _repository.GetLogbookByIdAsync(_logbookId).ConfigureAwait(true);
            if (logbook?.CloudlogStationProfileId is int savedId)
                SelectedStationProfile = StationProfiles.FirstOrDefault(p => p.StationId == savedId);

            if (SelectedStationProfile is null && StationProfiles.Count > 0)
                SelectedStationProfile = StationProfiles.FirstOrDefault(p => p.IsActive) ?? StationProfiles[0];

            StatusText = StationProfiles.Count == 0
                ? _l.Get("Logbook.Settings.Cloudlog.NoProfiles")
                : _l.Get("Logbook.Settings.Cloudlog.ProfilesLoaded", StationProfiles.Count);
        }
        finally
        {
            IsLoadingProfiles = false;
        }
    }

    [RelayCommand]
    private Task RefreshStationProfilesAsync() => LoadStationProfilesAsync();

    [RelayCommand]
    private async Task RetryFailedUploadsAsync()
    {
        ErrorText = "";
        await _upload.ResetFailedUploadsForRetryAsync(_logbookId).ConfigureAwait(true);
        StatusText = _l.Get("Logbook.Settings.Cloudlog.RetryStarted");
    }

    [RelayCommand(CanExecute = nameof(CanSendAllToCloudlog))]
    private async Task SendAllToCloudlogAsync()
    {
        ErrorText = "";
        StatusText = "";
        IsSendingAllToCloudlog = true;
        try
        {
            var progress = new Progress<(int Done, int Total)>(p =>
                StatusText = _l.Get("Logbook.Settings.Cloudlog.SendAllProgress", p.Done, p.Total));
            var result = await _upload.SendAllToCloudlogAsync(_logbookId, progress).ConfigureAwait(true);
            switch (result.Outcome)
            {
                case CloudlogBulkUploadOutcome.NotConfigured:
                    ErrorText = _l.Get("Logbook.Settings.Cloudlog.ConfigureIntegrationsFirst");
                    break;
                case CloudlogBulkUploadOutcome.NoStationProfile:
                    ErrorText = _l.Get("Logbook.Settings.Cloudlog.SendAllNeedsSave");
                    break;
                default:
                    StatusText = result.Total == 0
                        ? _l.Get("Logbook.Settings.Cloudlog.SendAllNothing")
                        : _l.Get("Logbook.Settings.Cloudlog.SendAllDone", result.Sent, result.Failed);
                    break;
            }
        }
        finally
        {
            IsSendingAllToCloudlog = false;
        }
    }

    private bool CanSendAllToCloudlog => CloudlogConfigured && !IsSendingAllToCloudlog;

    [RelayCommand]
    private async Task TestQrzAsync()
    {
        QrzTestStatus = _l.Get("Settings.Qrz.Testing");
        var settings = new QrzSettings
        {
            Enabled = true,
            Username = QrzUsername.Trim(),
            Password = QrzPassword
        };

        if (!settings.HasCredentials)
        {
            QrzTestStatus = _l.Get("Settings.Qrz.EnterCredentials");
            return;
        }

        try
        {
            var result = await _qrz.TestConnectionAsync(settings).ConfigureAwait(true);
            QrzTestStatus = FormatQrzTestStatus(result);
        }
        catch (Exception ex)
        {
            QrzTestStatus = ex.Message;
        }
    }

    private string FormatQrzTestStatus(OscarWatch.Core.Qrz.QrzConnectionTestResult result)
    {
        if (result.Ok)
        {
            return string.IsNullOrWhiteSpace(result.SubscriptionExpires)
                ? _l.Get("Settings.Qrz.ConnectionOkNoExpiry")
                : _l.Get("Settings.Qrz.ConnectionOk", result.SubscriptionExpires);
        }

        if (result.SubscriptionRequired)
            return _l.Get("Settings.Qrz.SubscriptionRequired");

        if (string.Equals(result.ErrorMessage, "timeout", StringComparison.Ordinal))
            return _l.Get("Settings.Qrz.Timeout");

        return _l.Get("Settings.Qrz.ConnectionFailed", result.ErrorMessage ?? "");
    }

    [RelayCommand]
    private async Task TestHamQthAsync()
    {
        HamQthTestStatus = _l.Get("Settings.HamQth.Testing");
        var settings = new HamQthSettings
        {
            Enabled = true,
            Username = HamQthUsername.Trim(),
            Password = HamQthPassword
        };

        if (!settings.HasCredentials)
        {
            HamQthTestStatus = _l.Get("Settings.HamQth.EnterCredentials");
            return;
        }

        try
        {
            var result = await _hamQth.TestConnectionAsync(settings).ConfigureAwait(true);
            HamQthTestStatus = FormatHamQthTestStatus(result);
        }
        catch (Exception ex)
        {
            HamQthTestStatus = ex.Message;
        }
    }

    private string FormatHamQthTestStatus(OscarWatch.Core.HamQth.HamQthConnectionTestResult result)
    {
        if (result.Ok)
            return _l.Get("Settings.HamQth.ConnectionOk");

        if (string.Equals(result.ErrorMessage, "timeout", StringComparison.Ordinal))
            return _l.Get("Settings.HamQth.Timeout");

        return _l.Get("Settings.HamQth.ConnectionFailed", result.ErrorMessage ?? "");
    }

    public bool TrySave([NotNullWhen(true)] out QsoLogbookCloudlogSettingsRequest? request)
    {
        request = null;
        ErrorText = "";

        if (CloudlogAutoUpload && !CloudlogConfigured)
        {
            ErrorText = _l.Get("Logbook.Settings.Cloudlog.ConfigureIntegrationsFirst");
            return false;
        }

        if (CloudlogAutoUpload && SelectedStationProfile is null)
        {
            ErrorText = _l.Get("Logbook.Settings.Cloudlog.StationRequired");
            return false;
        }

        if (!TryReadWsjtx(out var wsjtx))
            return false;

        if (!TryReadDxKeeper(out var dxKeeper))
            return false;

        if (!TryReadN3fjp(out var n3fjp))
            return false;

        request = new QsoLogbookCloudlogSettingsRequest
        {
            Id = _logbookId,
            CloudlogAutoUpload = CloudlogAutoUpload,
            CloudlogStationProfileId = SelectedStationProfile?.StationId
        };

        _settings.Current.Qrz = new QrzSettings
        {
            Enabled = QrzEnabled,
            Username = QrzUsername.Trim(),
            Password = QrzPassword
        };
        _settings.Current.HamQth = new HamQthSettings
        {
            Enabled = HamQthEnabled,
            Username = HamQthUsername.Trim(),
            Password = HamQthPassword
        };
        SaveCwKeyer();
        var qso = _settings.Current.QsoLogbook;
        var workedScopeChanged = qso.WorkedLookupActiveLogbookOnly != WorkedLookupActiveLogbookOnly;
        qso.ShowPotaField = ShowPotaField;
        qso.ShowSotaField = ShowSotaField;
        qso.ShowWwffField = ShowWwffField;
        qso.WorkedLookupActiveLogbookOnly = WorkedLookupActiveLogbookOnly;
        _settings.Current.WsjtxUdp = wsjtx;
        _wsjtxUdp.ApplySettings(wsjtx);
        _settings.Current.DxKeeper = dxKeeper;
        _dxKeeper.ApplySettings(dxKeeper);
        _settings.Current.N3fjp = n3fjp;
        _n3fjp.ApplySettings(n3fjp);
        _settings.RequestSave();
        if (workedScopeChanged)
            _activeLogbook.NotifyWorkedLookupScopeChanged();
        return true;
    }

    private bool TryReadWsjtx([NotNullWhen(true)] out WsjtxUdpSettings? settings)
    {
        settings = null;
        var host = WsjtxHost?.Trim() ?? "";
        if (!WsjtxUdpSettings.IsValidHost(host))
        {
            ErrorText = _l.Get("Logbook.Settings.Wsjtx.HostRequired");
            return false;
        }

        if (WsjtxPort is not decimal portValue
            || portValue != decimal.Truncate(portValue)
            || portValue < WsjtxUdpSettings.MinPort
            || portValue > WsjtxUdpSettings.MaxPort)
        {
            ErrorText = _l.Get("Logbook.Settings.Wsjtx.PortInvalid");
            return false;
        }

        settings = new WsjtxUdpSettings
        {
            Enabled = WsjtxEnabled,
            LotwSatelliteNames = WsjtxLotwSatelliteNames,
            Host = host,
            Port = (int)portValue
        };
        return true;
    }

    private bool TryReadDxKeeper([NotNullWhen(true)] out DxKeeperSettings? settings)
    {
        settings = null;
        var host = DxKeeperHost?.Trim() ?? "";
        if (!DxKeeperSettings.IsValidHost(host))
        {
            ErrorText = _l.Get("Logbook.Settings.DxKeeper.HostRequired");
            return false;
        }

        if (DxKeeperPort is not decimal portValue
            || portValue != decimal.Truncate(portValue)
            || portValue < DxKeeperSettings.MinPort
            || portValue > DxKeeperSettings.MaxPort)
        {
            ErrorText = _l.Get("Logbook.Settings.DxKeeper.PortInvalid");
            return false;
        }

        settings = new DxKeeperSettings
        {
            Enabled = DxKeeperEnabled,
            LotwSatelliteNames = DxKeeperLotwSatelliteNames,
            Host = host,
            Port = (int)portValue
        };
        return true;
    }

    [RelayCommand]
    private async Task TestDxKeeperAsync()
    {
        DxKeeperTestStatus = _l.Get("Logbook.Settings.DxKeeper.Testing");
        if (!TryReadDxKeeper(out var settings))
        {
            DxKeeperTestStatus = ErrorText;
            return;
        }

        try
        {
            var result = await _dxKeeper.TestConnectionAsync(settings.Host, settings.Port).ConfigureAwait(true);
            DxKeeperTestStatus = result.Ok
                ? _l.Get("Logbook.Settings.DxKeeper.Available", settings.Host, settings.Port)
                : _l.Get("Logbook.Settings.DxKeeper.Unavailable", settings.Host, settings.Port);
        }
        catch (Exception ex)
        {
            DxKeeperTestStatus = ex.Message;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRetryDxKeeperWaiting))]
    private async Task RetryDxKeeperWaitingAsync()
    {
        await _dxKeeper.RetryWaitingAsync().ConfigureAwait(true);
        RefreshDxKeeperWaiting();
        StatusText = _l.Get("Logbook.Settings.DxKeeper.RetryStarted");
    }

    public void RefreshDxKeeperWaiting()
    {
        DxKeeperWaitingCount = _dxKeeper.WaitingCount;
        DxKeeperLastError = string.IsNullOrWhiteSpace(_dxKeeper.LastError)
            ? ""
            : _l.Get("Logbook.Settings.DxKeeper.LastError", _dxKeeper.LastError);
        OnPropertyChanged(nameof(CanRetryDxKeeperWaiting));
        RetryDxKeeperWaitingCommand.NotifyCanExecuteChanged();
    }

    private bool TryReadN3fjp([NotNullWhen(true)] out N3fjpSettings? settings)
    {
        settings = null;
        var host = N3fjpHost?.Trim() ?? "";
        if (!N3fjpSettings.IsValidHost(host))
        {
            ErrorText = _l.Get("Logbook.Settings.N3fjp.HostRequired");
            return false;
        }

        if (N3fjpPort is not decimal portValue
            || portValue != decimal.Truncate(portValue)
            || portValue < N3fjpSettings.MinPort
            || portValue > N3fjpSettings.MaxPort)
        {
            ErrorText = _l.Get("Logbook.Settings.N3fjp.PortInvalid");
            return false;
        }

        settings = new N3fjpSettings
        {
            Enabled = N3fjpEnabled,
            LotwSatelliteNames = N3fjpLotwSatelliteNames,
            Host = host,
            Port = (int)portValue
        };
        return true;
    }

    [RelayCommand]
    private async Task TestN3fjpAsync()
    {
        N3fjpTestStatus = _l.Get("Logbook.Settings.N3fjp.Testing");
        if (!TryReadN3fjp(out var settings))
        {
            N3fjpTestStatus = ErrorText;
            return;
        }

        try
        {
            var result = await _n3fjp.TestConnectionAsync(settings.Host, settings.Port).ConfigureAwait(true);
            if (result.Ok)
            {
                var program = result.Program?.Describe();
                N3fjpTestStatus = string.IsNullOrWhiteSpace(program)
                    ? _l.Get("Logbook.Settings.N3fjp.Available", settings.Host, settings.Port)
                    : _l.Get("Logbook.Settings.N3fjp.AvailableProgram", program, settings.Host, settings.Port);
            }
            else
            {
                N3fjpTestStatus = string.IsNullOrWhiteSpace(result.ErrorMessage)
                    ? _l.Get("Logbook.Settings.N3fjp.Unavailable", settings.Host, settings.Port)
                    : result.ErrorMessage;
            }
        }
        catch (Exception ex)
        {
            N3fjpTestStatus = ex.Message;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRetryN3fjpWaiting))]
    private async Task RetryN3fjpWaitingAsync()
    {
        await _n3fjp.RetryWaitingAsync().ConfigureAwait(true);
        RefreshN3fjpWaiting();
        StatusText = _l.Get("Logbook.Settings.N3fjp.RetryStarted");
    }

    public void RefreshN3fjpWaiting()
    {
        N3fjpWaitingCount = _n3fjp.WaitingCount;
        N3fjpLastError = string.IsNullOrWhiteSpace(_n3fjp.LastError)
            ? ""
            : _l.Get("Logbook.Settings.N3fjp.LastError", _n3fjp.LastError);
        OnPropertyChanged(nameof(CanRetryN3fjpWaiting));
        RetryN3fjpWaitingCommand.NotifyCanExecuteChanged();
    }

    partial void OnCloudlogAutoUploadChanged(bool value) => OnPropertyChanged(nameof(CanSaveStationProfile));

    partial void OnSelectedStationProfileChanged(CloudlogStationProfile? value) =>
        OnPropertyChanged(nameof(CanSaveStationProfile));
}
