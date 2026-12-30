using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OscarWatch.Core.Services;
using OscarWatch.Core.Ssdv;
using OscarWatch.Localization;
using OscarWatch.Services;
using OscarWatch.Ssdv;

namespace OscarWatch.ViewModels;

public sealed record SsdvProfileOption(SsdvProfileId Id, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record SsdvChannelModeOption(SsdvInputChannelMode Mode, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record SsdvAudioDeviceOption(string Id, string DisplayName)
{
    public override string ToString() => DisplayName;
}

/// <summary>One decoded SSDV image in the session gallery.</summary>
public sealed partial class SsdvGalleryItem : ObservableObject, IDisposable
{
    public SsdvGalleryItem(
        SsdvImageKey key,
        SsdvImageStats stats,
        Bitmap bitmap,
        DateTime lastPacketUtc,
        string? satellite,
        string? savedImagePath,
        string? savedPacketsPath,
        long revision = 0)
    {
        Key = key;
        _stats = stats;
        _bitmap = bitmap;
        _lastPacketUtc = lastPacketUtc;
        _satellite = satellite;
        _savedImagePath = savedImagePath;
        _savedPacketsPath = savedPacketsPath;
        LastAppliedRevision = revision;
    }

    public SsdvImageKey Key { get; }
    public long LastAppliedRevision { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Caption))]
    [NotifyPropertyChangedFor(nameof(DetailSummary))]
    private SsdvImageStats _stats;

    [ObservableProperty]
    private Bitmap _bitmap;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Caption))]
    private DateTime _lastPacketUtc;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Caption))]
    private string? _satellite;

    [ObservableProperty]
    private string? _savedImagePath;

    [ObservableProperty]
    private string? _savedPacketsPath;

    public string Caption
    {
        get
        {
            var call = string.IsNullOrWhiteSpace(Stats.Callsign) ? "UNKNOWN" : Stats.Callsign;
            var satPrefix = string.IsNullOrWhiteSpace(Satellite) ? "" : $"{Satellite} · ";
            var eoiMark = Stats.HasEoi ? " (EOI)" : "";
            var idHex = Stats.ImageId is >= 0 and <= 0xFF ? $"{Stats.ImageId:X2}" : $"{Stats.ImageId:X4}";
            var genSuffix = Key.Generation > 0 ? $" ({Key.Generation + 1})" : "";
            return $"{satPrefix}{call} #{idHex}{genSuffix} · {Stats.ReceivedPacketCount}/{Stats.EstimatedTotalPackets}{eoiMark}";
        }
    }

    public string DetailSummary =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{Stats.WidthPixels}×{Stats.HeightPixels} · Q{Stats.Quality} · RS {Stats.TotalRsCorrectedBytes} B · {LastPacketUtc:HH:mm:ss}Z");

    public void UpdateFrom(SsdvSessionSnapshot snapshot, Bitmap newBitmap)
    {
        var old = Bitmap;
        Stats = snapshot.Stats;
        Bitmap = newBitmap;
        LastPacketUtc = snapshot.LastPacketUtc;
        Satellite = snapshot.Satellite;
        SavedImagePath = snapshot.SavedImagePath;
        SavedPacketsPath = snapshot.SavedPacketsPath;
        if (snapshot.Revision > LastAppliedRevision)
            LastAppliedRevision = snapshot.Revision;
        old.Dispose();
    }

    public void Dispose()
    {
        Bitmap.Dispose();
    }
}

public sealed partial class SsdvViewModel : ObservableObject, IDisposable
{
    private static readonly List<WeakReference<SsdvViewModel>> ActiveInstances = [];
    private static readonly object InstancesGate = new();

    private readonly SsdvReceiverService _receiver;
    private readonly ISettingsService _settingsService;
    private readonly ISatelliteDatabaseService _satDb;
    private readonly ILiveTrackerSnapshotProvider _trackerSnapshot;
    private readonly IKeepAwake _keepAwake;
    private readonly ILocalizationService _l;
    private readonly DispatcherTimer _meterTimer;

    private IDisposable? _keepAwakeLease;
    private long _uiClearEpoch;
    private bool _lastHasLiveInputConfigured;
    private bool _lastCanStart;

    public SsdvViewModel(
        SsdvReceiverService receiver,
        ISettingsService settingsService,
        ISatelliteDatabaseService satDb,
        ILiveTrackerSnapshotProvider trackerSnapshot,
        IKeepAwake keepAwake,
        ILocalizationService localization)
    {
        _receiver = receiver;
        _settingsService = settingsService;
        _satDb = satDb;
        _trackerSnapshot = trackerSnapshot;
        _keepAwake = keepAwake;
        _l = localization;

        _receiver.SatelliteNameProvider = GetFocusedSatelliteName;
        _receiver.SessionUpdated += OnSessionUpdated;
        _receiver.StatusChanged += OnStatusChanged;

        ProfileOptions =
        [
            new(SsdvProfileId.Auto, _l.Get("Ssdv.Profile.Auto")),
            new(SsdvProfileId.PacketStreamOnly, _l.Get("Ssdv.Profile.PacketStream")),
            new(SsdvProfileId.Io86Il2p1200, _l.Get("Ssdv.Profile.Io86Il2p")),
            new(SsdvProfileId.HadesFsk, _l.Get("Ssdv.Profile.HadesFsk")),
            new(SsdvProfileId.GeoscanGfsk9600, _l.Get("Ssdv.Profile.GeoscanGfsk")),
            new(SsdvProfileId.HadesGmsk9600, _l.Get("Ssdv.Profile.HadesGmsk")),
            new(SsdvProfileId.Ao123Bpsk9600, _l.Get("Ssdv.Profile.Ao123Bpsk")),
        ];

        ChannelModeOptions =
        [
            new(SsdvInputChannelMode.MonoAudio, _l.Get("Ssdv.ChannelMode.Mono")),
            new(SsdvInputChannelMode.StereoIq, _l.Get("Ssdv.ChannelMode.StereoIq")),
        ];

        var s = _settingsService.Current.Ssdv;
        _selectedProfileOption = ProfileOptions.FirstOrDefault(p => p.Id == s.Profile) ?? ProfileOptions[0];
        _selectedChannelModeOption = ChannelModeOptions.FirstOrDefault(c => c.Mode == s.InputChannelMode) ?? ChannelModeOptions[0];
        _autoSaveImages = s.AutoSaveImages;
        _saveRawPackets = s.SaveRawPackets;
        _udpListenEnabled = s.UdpListenEnabled;
        _udpListenPort = SsdvSettings.ClampUdpPort(s.UdpListenPort);
        _keepAwakeWhileListening = s.KeepAwakeWhileListening;
        _statusText = _l.Get("Ssdv.Status.Idle");

        RefreshInputDevices();
        UpdateReceiverStatus(_receiver.GetStatus());
        _lastHasLiveInputConfigured = HasLiveInputConfigured;
        _lastCanStart = CanStart;

        _meterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _meterTimer.Tick += (_, _) =>
        {
            InputLevelPercent = _receiver.Audio.IsCapturing ? _receiver.Audio.InputPeak * 100.0 : 0.0;
            RefreshLiveInputAvailability();
        };

        Gallery.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(GalleryCountText));
            OnPropertyChanged(nameof(HasGalleryItems));
        };

        lock (InstancesGate)
            ActiveInstances.Add(new WeakReference<SsdvViewModel>(this));
    }

    public ObservableCollection<SsdvGalleryItem> Gallery { get; } = [];
    public ObservableCollection<SsdvAudioDeviceOption> InputDeviceOptions { get; } = [];
    public IReadOnlyList<SsdvProfileOption> ProfileOptions { get; }
    public IReadOnlyList<SsdvChannelModeOption> ChannelModeOptions { get; }

    public string PictureFolder => SsdvPaths.ResolveDirectory(_settingsService.Current.Ssdv.OutputFolder).Path;

    public (double Width, double Height)? SavedWindowSize
    {
        get
        {
            var s = _settingsService.Current.Ssdv;
            return s.WindowWidth is > 400 and var w && s.WindowHeight is > 300 and var h ? (w, h) : null;
        }
        set
        {
            if (value is not { } size)
                return;
            var s = _settingsService.Current.Ssdv;
            s.WindowWidth = (int)Math.Round(size.Width);
            s.WindowHeight = (int)Math.Round(size.Height);
            _settingsService.RequestSave();
        }
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleListenCommand))]
    [NotifyPropertyChangedFor(nameof(CanEditNetworkSettings))]
    [NotifyPropertyChangedFor(nameof(CanEditUdpPort))]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    [NotifyPropertyChangedFor(nameof(CanToggleListen))]
    [NotifyPropertyChangedFor(nameof(ListenButtonText))]
    [NotifyPropertyChangedFor(nameof(StateBadgeText))]
    private bool _isRunning;

    public bool CanEditNetworkSettings => !IsRunning;
    public bool CanEditUdpPort => !IsRunning && UdpListenEnabled;
    public bool CanToggleListen => IsRunning || CanStart;
    public string ListenButtonText => _l.Get(IsRunning ? "Ssdv.Stop" : "Ssdv.Start");
    public string StateBadgeText => _l.Get(IsRunning ? "Ssdv.State.Listening" : "Ssdv.State.Idle");
    public string GalleryCountText => Gallery.Count.ToString(CultureInfo.InvariantCulture);
    public bool HasGalleryItems => Gallery.Count > 0;

    [ObservableProperty]
    private string _statusText;

    [ObservableProperty]
    private string _telemetryText = "";

    [ObservableProperty]
    private string _packetSummaryText = "";

    [ObservableProperty]
    private double _packetProgressPercent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InputLevelText))]
    [NotifyPropertyChangedFor(nameof(IsInputLevelGood))]
    [NotifyPropertyChangedFor(nameof(IsInputLevelHot))]
    private double _inputLevelPercent;

    public string InputLevelText => $"{Math.Round(InputLevelPercent):0}%";
    public bool IsInputLevelGood => InputLevelPercent >= 15 && InputLevelPercent < 90;
    public bool IsInputLevelHot => InputLevelPercent >= 90;

    [ObservableProperty]
    private bool _showInputLevel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLiveInputConfigured))]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    [NotifyPropertyChangedFor(nameof(CanToggleListen))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleListenCommand))]
    private SsdvProfileOption _selectedProfileOption;

    [ObservableProperty]
    private SsdvChannelModeOption _selectedChannelModeOption;

    [ObservableProperty]
    private SsdvAudioDeviceOption? _selectedInputDevice;

    [ObservableProperty]
    private bool _autoSaveImages;

    [ObservableProperty]
    private bool _saveRawPackets;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditUdpPort))]
    [NotifyPropertyChangedFor(nameof(HasLiveInputConfigured))]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    [NotifyPropertyChangedFor(nameof(CanToggleListen))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleListenCommand))]
    private bool _udpListenEnabled;

    [ObservableProperty]
    private int _udpListenPort;

    [ObservableProperty]
    private bool _keepAwakeWhileListening;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayedBitmap))]
    [NotifyPropertyChangedFor(nameof(DisplayedCaption))]
    [NotifyPropertyChangedFor(nameof(HasSelectedItem))]
    [NotifyCanExecuteChangedFor(nameof(SaveSelectedImageCommand))]
    private SsdvGalleryItem? _selectedGalleryItem;

    public Bitmap? DisplayedBitmap => SelectedGalleryItem?.Bitmap;

    public string DisplayedCaption =>
        SelectedGalleryItem is { } item
            ? $"{item.Caption} · {item.DetailSummary}"
            : _l.Get("Ssdv.EmptyCaption");

    public bool HasSelectedItem => SelectedGalleryItem is not null;

    public bool HasLiveInputConfigured =>
        UdpListenEnabled || ResolveActiveProfile(SelectedProfileOption.Id) != SsdvProfileId.PacketStreamOnly;

    public bool CanStart => !IsRunning && HasLiveInputConfigured;

    /// <summary>
    /// Re-evaluates live-input availability when tracker focus changes while Auto profile is selected.
    /// </summary>
    public void RefreshLiveInputAvailability()
    {
        var hasLiveInput = HasLiveInputConfigured;
        var canStart = CanStart;
        if (hasLiveInput == _lastHasLiveInputConfigured && canStart == _lastCanStart)
            return;

        _lastHasLiveInputConfigured = hasLiveInput;
        _lastCanStart = canStart;
        OnPropertyChanged(nameof(HasLiveInputConfigured));
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanToggleListen));
        StartCommand.NotifyCanExecuteChanged();
        ToggleListenCommand.NotifyCanExecuteChanged();

        if (!IsRunning && string.IsNullOrWhiteSpace(_receiver.GetStatus().LastError))
        {
            StatusText = hasLiveInput
                ? _l.Get("Ssdv.Status.Idle")
                : _l.Get("Ssdv.Status.NoLiveInput");
        }
    }

    partial void OnSelectedProfileOptionChanged(SsdvProfileOption value)
    {
        _settingsService.Current.Ssdv.Profile = value.Id;
        _settingsService.RequestSave();
        if (!IsRunning)
            UpdateReceiverStatus(_receiver.GetStatus());
    }

    partial void OnSelectedChannelModeOptionChanged(SsdvChannelModeOption value)
    {
        _settingsService.Current.Ssdv.InputChannelMode = value.Mode;
        _settingsService.RequestSave();
    }

    partial void OnSelectedInputDeviceChanged(SsdvAudioDeviceOption? value)
    {
        if (value is null)
            return;
        _settingsService.Current.Ssdv.InputDeviceId = value.Id;
        // Keep the display name empty for the "System default" option so PortAudio selects DefaultInputDevice.
        _settingsService.Current.Ssdv.InputDeviceDisplayName = string.IsNullOrEmpty(value.Id) ? "" : value.DisplayName;
        _settingsService.RequestSave();
    }

    partial void OnAutoSaveImagesChanged(bool value)
    {
        _settingsService.Current.Ssdv.AutoSaveImages = value;
        _settingsService.RequestSave();
    }

    partial void OnSaveRawPacketsChanged(bool value)
    {
        _settingsService.Current.Ssdv.SaveRawPackets = value;
        _settingsService.RequestSave();
    }

    partial void OnUdpListenEnabledChanged(bool value)
    {
        if (IsRunning)
            return;
        _settingsService.Current.Ssdv.UdpListenEnabled = value;
        _settingsService.RequestSave();
        UpdateReceiverStatus(_receiver.GetStatus());
    }

    partial void OnUdpListenPortChanged(int value)
    {
        if (IsRunning)
            return;
        _settingsService.Current.Ssdv.UdpListenPort = SsdvSettings.ClampUdpPort(value);
        _settingsService.RequestSave();
    }

    partial void OnKeepAwakeWhileListeningChanged(bool value)
    {
        _settingsService.Current.Ssdv.KeepAwakeWhileListening = value;
        _settingsService.RequestSave();
        UpdateKeepAwake();
    }

    partial void OnSelectedGalleryItemChanged(SsdvGalleryItem? value)
    {
        UpdateSelectedStats(value?.Stats);
    }

    public void OnWindowOpened()
    {
        _meterTimer.Start();
        UpdateReceiverStatus(_receiver.GetStatus());
    }

    public void OnWindowClosed()
    {
        _meterTimer.Stop();
        if (_receiver.IsRunning)
        {
            _ = StopOnWindowClosedAsync();
        }
        else
        {
            UpdateKeepAwake();
        }
    }

    private async Task StopOnWindowClosedAsync()
    {
        try
        {
            await _receiver.StopAsync().ConfigureAwait(true);
            UpdateReceiverStatus(_receiver.GetStatus());
        }
        catch
        {
            UpdateKeepAwake();
        }
    }

    [RelayCommand(CanExecute = nameof(CanToggleListen))]
    private Task ToggleListenAsync() => IsRunning ? StopAsync() : StartAsync();

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        var settings = _settingsService.Current.Ssdv;
        var profile = ResolveActiveProfile(settings.Profile);
        await _receiver.StartAsync(settings, profile).ConfigureAwait(true);
        UpdateReceiverStatus(_receiver.GetStatus());
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private async Task StopAsync()
    {
        await _receiver.StopAsync().ConfigureAwait(true);
        UpdateReceiverStatus(_receiver.GetStatus());
    }

    [RelayCommand]
    private void RefreshInputDevices()
    {
        InputDeviceOptions.Clear();
        InputDeviceOptions.Add(new SsdvAudioDeviceOption("", _l.Get("Ssdv.Input.Default")));
        foreach (var dev in _receiver.Audio.GetInputDevices())
            InputDeviceOptions.Add(new SsdvAudioDeviceOption(dev.Id, dev.DisplayName));

        var savedId = _settingsService.Current.Ssdv.InputDeviceId;
        SelectedInputDevice = InputDeviceOptions.FirstOrDefault(d => string.Equals(d.Id, savedId, StringComparison.Ordinal))
            ?? InputDeviceOptions[0];
    }

    [RelayCommand(CanExecute = nameof(HasSelectedItem))]
    private void SaveSelectedImage()
    {
        if (SelectedGalleryItem is not { } item)
            return;

        try
        {
            var saved = _receiver.SaveSessionToFolder(item.Key, _settingsService.Current.Ssdv);
            if (saved?.SavedImagePath is { } path)
                StatusText = _l.Get("Ssdv.Status.Saved", Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            StatusText = _l.Get("Ssdv.Status.Error", ex.Message);
        }
    }

    [RelayCommand]
    private void ClearSession()
    {
        // Increment the UI clear epoch atomically inside _receiver's write lock after all
        // in-flight publishers have finished, so no pre-clear snapshot can be stamped with the new epoch.
        _receiver.ClearSessions(() => Interlocked.Increment(ref _uiClearEpoch));
        SelectedGalleryItem = null;
        foreach (var item in Gallery)
            item.Dispose();
        Gallery.Clear();
        PacketSummaryText = "";
        PacketProgressPercent = 0;
        TelemetryText = "";
    }

    [RelayCommand]
    private void OpenPictureFolder()
    {
        try
        {
            var folder = PictureFolder;
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
        }
        catch
        {
            // Ignore shell open failures.
        }
    }

    public async Task ImportPacketFileAsync(string path)
    {
        try
        {
            var settings = _settingsService.Current.Ssdv;
            var changed = await Task.Run(() => _receiver.ImportPacketFile(path, settings)).ConfigureAwait(true);
            StatusText = changed > 0
                ? _l.Get("Ssdv.Status.Imported", Path.GetFileName(path), changed)
                : _l.Get("Ssdv.Status.NoPacketsFound", Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            StatusText = _l.Get("Ssdv.Status.Error", ex.Message);
        }
    }

    public async Task DecodeWavFileAsync(string path)
    {
        try
        {
            var settings = _settingsService.Current.Ssdv;
            var profile = ResolveActiveProfile(settings.Profile);
            var packets = await Task.Run(() => _receiver.DecodeWavFile(path, profile, settings)).ConfigureAwait(true);
            StatusText = packets > 0
                ? _l.Get("Ssdv.Status.DecodedWav", Path.GetFileName(path), packets)
                : _l.Get("Ssdv.Status.NoPacketsFound", Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            StatusText = _l.Get("Ssdv.Status.Error", ex.Message);
        }
    }

    public static void ReleaseActiveBitmapsOnUiThread()
    {
        List<SsdvViewModel> live = [];
        lock (InstancesGate)
        {
            foreach (var weak in ActiveInstances)
            {
                if (weak.TryGetTarget(out var vm))
                    live.Add(vm);
            }

            ActiveInstances.Clear();
        }

        foreach (var vm in live)
        {
            vm.SelectedGalleryItem = null;
            foreach (var item in vm.Gallery)
                item.Dispose();
            vm.Gallery.Clear();
        }
    }

    public void Dispose()
    {
        _meterTimer.Stop();
        _receiver.SessionUpdated -= OnSessionUpdated;
        _receiver.StatusChanged -= OnStatusChanged;
        _keepAwakeLease?.Dispose();
        _keepAwakeLease = null;
    }

    private SsdvProfileId ResolveActiveProfile(SsdvProfileId configured)
    {
        if (configured != SsdvProfileId.Auto)
            return configured;

        var norad = _trackerSnapshot.FocusedNoradId;
        if (!string.IsNullOrWhiteSpace(norad))
        {
            var sat = _satDb.TryGetEntry("", norad);
            var mode = sat?.Modes.FirstOrDefault(m => SsdvProfileResolver.IsSsdvModeType(m.Type));
            if (mode is not null)
                return SsdvProfileResolver.ResolveForModeType(mode.Type);
        }

        return SsdvProfileId.PacketStreamOnly;
    }

    private string? GetFocusedSatelliteName()
    {
        var norad = _trackerSnapshot.FocusedNoradId;
        return string.IsNullOrWhiteSpace(norad) ? null : _satDb.TryGetEntry("", norad)?.Name;
    }

    private void OnSessionUpdated(SsdvSessionSnapshot snapshot)
    {
        var epoch = Volatile.Read(ref _uiClearEpoch);
        Dispatcher.UIThread.Post(() =>
        {
            if (epoch != Volatile.Read(ref _uiClearEpoch))
                return;
            ApplySnapshotOnUiThread(snapshot);
        });
    }

    private void OnStatusChanged(SsdvReceiverStatus status)
    {
        Dispatcher.UIThread.Post(() => UpdateReceiverStatus(status));
    }

    private void ApplySnapshotOnUiThread(SsdvSessionSnapshot snapshot)
    {
        var existing = Gallery.FirstOrDefault(g => g.Key == snapshot.Key);
        if (existing is not null && snapshot.Revision > 0 && snapshot.Revision < existing.LastAppliedRevision)
            return;

        Bitmap bitmap;
        try
        {
            using var ms = new MemoryStream(snapshot.JpegBytes, writable: false);
            bitmap = new Bitmap(ms);
        }
        catch
        {
            return;
        }

        if (existing is not null)
        {
            existing.UpdateFrom(snapshot, bitmap);
            if (SelectedGalleryItem == existing)
            {
                OnPropertyChanged(nameof(DisplayedBitmap));
                OnPropertyChanged(nameof(DisplayedCaption));
                UpdateSelectedStats(existing.Stats);
            }
            else if (SelectedGalleryItem is null)
            {
                SelectedGalleryItem = existing;
            }
        }
        else
        {
            var created = new SsdvGalleryItem(
                snapshot.Key,
                snapshot.Stats,
                bitmap,
                snapshot.LastPacketUtc,
                snapshot.Satellite,
                snapshot.SavedImagePath,
                snapshot.SavedPacketsPath,
                snapshot.Revision);
            Gallery.Insert(0, created);
            SelectedGalleryItem = created;
        }
    }

    private void UpdateSelectedStats(SsdvImageStats? stats)
    {
        if (stats is null)
        {
            PacketSummaryText = "";
            PacketProgressPercent = 0;
            return;
        }

        var total = Math.Max(1, stats.EstimatedTotalPackets);
        PacketProgressPercent = Math.Clamp(stats.ReceivedPacketCount * 100.0 / total, 0, 100);
        PacketSummaryText = _l.Get(
            "Ssdv.PacketProgress",
            stats.ReceivedPacketCount,
            stats.EstimatedTotalPackets,
            stats.TotalRsCorrectedBytes);
    }

    private void UpdateReceiverStatus(SsdvReceiverStatus status)
    {
        IsRunning = status.IsRunning;
        ShowInputLevel = status.IsAudioCapturing;
        UpdateKeepAwake();
        RefreshLiveInputAvailability();

        if (!string.IsNullOrWhiteSpace(status.LastError))
        {
            StatusText = string.Equals(status.LastError, SsdvReceiverService.NoLiveInputMessage, StringComparison.Ordinal)
                ? _l.Get("Ssdv.Status.NoLiveInput")
                : _l.Get("Ssdv.Status.Error", status.LastError);
        }
        else if (!status.IsRunning)
        {
            StatusText = HasLiveInputConfigured
                ? _l.Get("Ssdv.Status.Idle")
                : _l.Get("Ssdv.Status.NoLiveInput");
        }
        else if (status.IsUdpListening && status.IsAudioCapturing)
        {
            StatusText = _l.Get("Ssdv.Status.ListeningAudioAndUdp", status.ActiveProfile, status.UdpPort);
        }
        else if (status.IsUdpListening)
        {
            StatusText = _l.Get("Ssdv.Status.ListeningUdp", status.UdpPort);
        }
        else if (status.IsAudioCapturing)
        {
            StatusText = _l.Get("Ssdv.Status.ListeningAudio", status.ActiveProfile);
        }
        else
        {
            StatusText = _l.Get("Ssdv.Status.Ready");
        }

        TelemetryText = status.TotalValidPackets > 0
            ? _l.Get("Ssdv.Telemetry", status.TotalValidPackets, status.TotalRsCorrectedBytes, status.TotalErasureRecovered)
            : "";
    }

    private void UpdateKeepAwake()
    {
        var shouldHold = KeepAwakeWhileListening && IsRunning;
        if (shouldHold && _keepAwakeLease is null)
            _keepAwakeLease = _keepAwake.Acquire("OscarWatch SSDV is listening for pictures");
        else if (!shouldHold && _keepAwakeLease is not null)
        {
            _keepAwakeLease.Dispose();
            _keepAwakeLease = null;
        }
    }
}
