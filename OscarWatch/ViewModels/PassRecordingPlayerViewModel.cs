using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OscarWatch.Core.Display;
using OscarWatch.Core.Models;
using OscarWatch.Core.Recording;
using OscarWatch.Core.Services;
using OscarWatch.Help;
using OscarWatch.Localization;
using OscarWatch.Recording;
using Serilog;

namespace OscarWatch.ViewModels;

public sealed partial class PassRecordingPlayerListItem : ObservableObject
{
    public required string AudioPath { get; init; }
    public required string Title { get; init; }
    public required string Subtitle { get; init; }
    public required string TimestampText { get; init; }
    public required string FormatBadge { get; init; }
    public required bool IsMp3 { get; init; }
    public required bool HasSidecar { get; init; }
    public required DateTime? FileNameUtcMinute { get; init; }
    public required string SatelliteDisplayName { get; init; }
    public DateOnly? DayUtc { get; init; }
}

public sealed record PassRecordingSatelliteFilterOption(string Label, string? SatelliteKey)
{
    public override string ToString() => Label;
}

public sealed record PassRecordingDayFilterOption(string Label, DateOnly? DayUtc)
{
    public override string ToString() => Label;
}

public sealed partial class PassRecordingMarkerRow : ObservableObject
{
    public required PassRecordingMarker Marker { get; init; }
    public required string TimeText { get; init; }
    public required string KindText { get; init; }
    public required string Title { get; init; }
    public required string Detail { get; init; }
    public required bool CanSeek { get; init; }
    public bool IsQso => Marker.Kind == PassRecordingMarkerKind.Qso;
    public bool IsTransmitter => Marker.Kind == PassRecordingMarkerKind.Transmitter;
    public bool IsPassEvent => Marker.Kind is PassRecordingMarkerKind.PredictedAos or PassRecordingMarkerKind.PredictedLos;
}

public partial class PassRecordingPlayerViewModel : ViewModelBase, IDisposable
{
    private static readonly ILogger Log = Serilog.Log.ForContext<PassRecordingPlayerViewModel>();

    private readonly ISettingsService _settings;
    private readonly IQsoLogbookRepository _logbook;
    private readonly IActiveLogbookService _activeLogbook;
    private readonly IAudioRecordingService _recording;
    private readonly FfmpegLocator _ffmpegLocator;
    private readonly FfmpegWavDecoder _decoder;
    private readonly PassRecordingPlaybackService _playback;
    private readonly ILocalizationService _l;
    private readonly DispatcherTimer _positionTimer;
    private CancellationTokenSource? _loadCts;
    private string? _tempDecodePath;
    private string? _loadedAudioPath;
    private PassRecordingSidecar? _loadedSidecar;
    private PassRecordingTimeWindow? _timeWindow;
    private bool _disposed;
    private readonly List<PassRecordingPlayerListItem> _allRecordings = [];
    private readonly List<PassRecordingMarkerRow> _allMarkerRows = [];
    private bool _suppressFilterApply;

    public PassRecordingPlayerViewModel(
        ISettingsService settings,
        IQsoLogbookRepository logbook,
        IActiveLogbookService activeLogbook,
        IAudioRecordingService recording,
        FfmpegLocator ffmpegLocator,
        PassRecordingPlaybackService playback,
        ILocalizationService localization,
        FfmpegWavDecoder? decoder = null)
    {
        _settings = settings;
        _logbook = logbook;
        _activeLogbook = activeLogbook;
        _recording = recording;
        _ffmpegLocator = ffmpegLocator;
        _decoder = decoder ?? new FfmpegWavDecoder(locator: ffmpegLocator);
        _playback = playback;
        _l = localization;

        _playback.PlaybackEnded += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            IsPlaying = false;
            PositionSeconds = DurationSeconds;
            RefreshTransportLabels();
        });
        _playback.DeviceLostChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            IsPlaying = false;
            BannerText = _l.Get("RecordingPlayer.Banner.DeviceLost");
            ShowBanner = true;
        });

        _positionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _positionTimer.Tick += (_, _) =>
        {
            if (!IsPlaying)
                return;
            PositionSeconds = _playback.Position.TotalSeconds;
            RefreshTransportLabels();
        };
    }

    public ObservableCollection<PassRecordingPlayerListItem> Recordings { get; } = [];
    public ObservableCollection<PassRecordingMarkerRow> MarkerRows { get; } = [];
    public ObservableCollection<PassRecordingSatelliteFilterOption> SatelliteFilterOptions { get; } = [];
    public ObservableCollection<PassRecordingDayFilterOption> DayFilterOptions { get; } = [];

    [ObservableProperty] private PassRecordingPlayerListItem? _selectedRecording;
    [ObservableProperty] private PassRecordingMarkerRow? _selectedMarker;
    [ObservableProperty] private PassRecordingSatelliteFilterOption? _selectedSatelliteFilter;
    [ObservableProperty] private PassRecordingDayFilterOption? _selectedDayFilter;
    [ObservableProperty] private string _searchQuery = "";
    [ObservableProperty] private string _recordingCountText = "0";
    [ObservableProperty] private string _markerCountText = "0";
    [ObservableProperty] private bool _hasRecordings;
    [ObservableProperty] private bool _hasMarkers;
    [ObservableProperty] private bool _hasSelectedRecording;
    [ObservableProperty] private string _selectedFormatBadge = "";
    [ObservableProperty] private string _selectedQsoCountText = "";
    [ObservableProperty] private bool _showSelectedQsoBadge;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMarkerFilterAll))]
    [NotifyPropertyChangedFor(nameof(IsMarkerFilterQso))]
    private bool _showQsoMarkersOnly;
    public bool IsMarkerFilterAll => !ShowQsoMarkersOnly;
    public bool IsMarkerFilterQso => ShowQsoMarkersOnly;
    [ObservableProperty] private string _hoverTimeText = "";
    [ObservableProperty] private string _headerTitle = "";
    [ObservableProperty] private string _headerSubtitle = "";
    [ObservableProperty] private string _bannerText = "";
    [ObservableProperty] private bool _showBanner;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayPauseLabel))]
    [NotifyPropertyChangedFor(nameof(PlayPauseButtonText))]
    private bool _isPlaying;
    [ObservableProperty] private bool _canPlay;

    public string PlayPauseLabel => IsPlaying ? "❚❚" : "▶";
    public string PlayPauseButtonText => IsPlaying
        ? _l.Get("RecordingPlayer.Pause")
        : _l.Get("RecordingPlayer.Play");
    [ObservableProperty] private double _positionSeconds;
    [ObservableProperty] private double _durationSeconds;
    [ObservableProperty] private string _positionText = "00:00";
    [ObservableProperty] private string _durationText = "00:00";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VolumePercentText))]
    private double _volume = 1.0;
    public string VolumePercentText => $"{Math.Round(Volume * 100):0}%";
    [ObservableProperty] private string _outputDeviceText = "";
    [ObservableProperty] private string _emptyListText = "";
    [ObservableProperty] private string _filterEmptyText = "";
    [ObservableProperty] private IReadOnlyList<PassRecordingPeakColumn>? _peaks;
    [ObservableProperty] private IReadOnlyList<PassRecordingMarker>? _markers;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "";

    public async Task InitializeAsync()
    {
        EmptyListText = _l.Get("RecordingPlayer.EmptyList");
        FilterEmptyText = _l.Get("RecordingPlayer.Filter.Empty");
        HoverTimeText = _l.Get("RecordingPlayer.Waveform.ScrubHint");
        RefreshOutputDeviceText();
        await RefreshLibraryAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task RefreshLibraryAsync()
    {
        var folder = _settings.Current.PassRecording?.OutputFolder;
        var entries = await Task.Run(() => PassRecordingLibrary.List(folder)).ConfigureAwait(true);

        var previousSatellite = SelectedSatelliteFilter?.SatelliteKey;
        var previousDay = SelectedDayFilter?.DayUtc;
        var previousPath = SelectedRecording?.AudioPath;

        _allRecordings.Clear();
        foreach (var entry in entries)
        {
            var when = entry.FileNameUtcMinute ?? entry.LastWriteUtc;
            var stamp = when.ToString("dd MMM yyyy HH:mm") + " UTC";
            var container = entry.IsMp3 ? "MP3" : "WAV";
            _allRecordings.Add(new PassRecordingPlayerListItem
            {
                AudioPath = entry.AudioPath,
                Title = entry.SatelliteDisplayName,
                Subtitle = $"{stamp} · {container}",
                TimestampText = stamp,
                FormatBadge = container,
                IsMp3 = entry.IsMp3,
                HasSidecar = entry.HasSidecar,
                FileNameUtcMinute = entry.FileNameUtcMinute,
                SatelliteDisplayName = entry.SatelliteDisplayName,
                DayUtc = DateOnly.FromDateTime(when.ToUniversalTime())
            });
        }

        RebuildFilterOptions(previousSatellite, previousDay);
        ApplyFilters(preserveSelectionPath: previousPath);

        if (_allRecordings.Count == 0)
        {
            ClearLoaded();
            StatusText = EmptyListText;
        }
    }

    partial void OnSelectedSatelliteFilterChanged(PassRecordingSatelliteFilterOption? value)
    {
        if (_suppressFilterApply)
            return;
        ApplyFilters(preserveSelectionPath: SelectedRecording?.AudioPath);
    }

    partial void OnSelectedDayFilterChanged(PassRecordingDayFilterOption? value)
    {
        if (_suppressFilterApply)
            return;
        ApplyFilters(preserveSelectionPath: SelectedRecording?.AudioPath);
    }

    partial void OnSearchQueryChanged(string value)
    {
        if (_suppressFilterApply)
            return;
        ApplyFilters(preserveSelectionPath: SelectedRecording?.AudioPath);
    }

    partial void OnShowQsoMarkersOnlyChanged(bool value) => ApplyMarkerFilter();

    partial void OnSelectedRecordingChanged(PassRecordingPlayerListItem? value)
    {
        HasSelectedRecording = value is not null;
        if (value is null)
            return;
        _ = LoadRecordingAsync(value);
    }

    partial void OnSelectedMarkerChanged(PassRecordingMarkerRow? value)
    {
        if (value is null || !value.CanSeek || value.Marker.SecondsFromStart is not { } seconds)
            return;
        SeekTo(seconds);
    }

    partial void OnVolumeChanged(double value)
    {
        _playback.Gain = (float)Math.Clamp(value, 0, 2);
    }

    [RelayCommand]
    private void TogglePlayPause()
    {
        if (IsPlaying)
        {
            _playback.Pause();
            IsPlaying = false;
            _positionTimer.Stop();
            return;
        }

        if (!CanPlay || string.IsNullOrEmpty(_loadedAudioPath))
            return;

        try
        {
            var settings = _settings.Current.PassRecording ?? new PassRecordingSettings();
            _playback.Play(settings.PlaybackDeviceId, settings.PlaybackDeviceDisplayName);
            OutputDeviceText = string.IsNullOrWhiteSpace(_playback.OutputDeviceName)
                ? _l.Get("RecordingPlayer.Output.Default")
                : _l.Get("RecordingPlayer.Output.Named", _playback.OutputDeviceName);
            IsPlaying = true;
            _positionTimer.Start();
            UpdateRadioOutputBanner();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Pass recording playback failed to start");
            BannerText = ex.Message;
            ShowBanner = true;
            IsPlaying = false;
        }
    }

    [RelayCommand]
    private void SeekBack10() => SeekRelative(-10);

    [RelayCommand]
    private void SeekForward10() => SeekRelative(10);

    [RelayCommand]
    private void SeekBack60() => SeekRelative(-60);

    [RelayCommand]
    private void SeekForward60() => SeekRelative(60);

    [RelayCommand]
    private void SeekStart() => SeekTo(0);

    [RelayCommand]
    private void SeekEnd() => SeekTo(DurationSeconds);

    [RelayCommand]
    private void SeekPreviousMarker()
    {
        var previous = _allMarkerRows
            .Where(r => r.CanSeek && r.Marker.SecondsFromStart is { } s && s < PositionSeconds - 1.5)
            .Select(r => r.Marker.SecondsFromStart!.Value)
            .OrderByDescending(s => s)
            .FirstOrDefault();

        SeekTo(previous);
    }

    [RelayCommand]
    private void SeekNextMarker()
    {
        var next = _allMarkerRows
            .Where(r => r.CanSeek && r.Marker.SecondsFromStart is { } s && s > PositionSeconds + 1.5)
            .Select(r => r.Marker.SecondsFromStart!.Value)
            .OrderBy(s => s)
            .Cast<double?>()
            .FirstOrDefault();

        SeekTo(next ?? DurationSeconds);
    }

    [RelayCommand]
    private void SetMarkerFilter(string? filter)
    {
        ShowQsoMarkersOnly = string.Equals(filter, "Qso", StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand]
    private void OpenRecordingsFolder()
    {
        try
        {
            RecordingFileNameFormat.OpenOutputFolder(_settings.Current.PassRecording?.OutputFolder);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not open recordings folder from Audio Explorer");
            StatusText = ex.Message;
        }
    }

    [RelayCommand]
    private void RevealSelectedFile()
    {
        var path = SelectedRecording?.AudioPath;
        if (string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            }
            else if (OperatingSystem.IsMacOS())
            {
                Process.Start(new ProcessStartInfo("open", $"-R \"{path}\"") { UseShellExecute = false });
            }
            else
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    RecordingFileNameFormat.OpenOutputFolder(dir);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not reveal recording file {Path}", path);
            StatusText = ex.Message;
        }
    }

    [RelayCommand]
    private void OpenHelp() => HelpLauncher.TryOpenHelp("pass-recordings");

    public void SeekFromWaveform(double seconds) => SeekTo(seconds);

    public void UpdateHoverSeconds(double? seconds)
    {
        HoverTimeText = seconds is { } s
            ? _l.Get("RecordingPlayer.Waveform.HoverTime", FormatClock(s))
            : _l.Get("RecordingPlayer.Waveform.ScrubHint");
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _positionTimer.Stop();
        _loadCts?.Cancel();
        _playback.Stop();
        CleanupTempDecode();
        _playback.Dispose();
    }

    private void SeekRelative(double deltaSeconds) =>
        SeekTo(PositionSeconds + deltaSeconds);

    private void SeekTo(double seconds)
    {
        seconds = Math.Clamp(seconds, 0, Math.Max(0, DurationSeconds));
        PositionSeconds = seconds;
        _playback.Seek(TimeSpan.FromSeconds(seconds));
        RefreshTransportLabels();
    }

    private async Task LoadRecordingAsync(PassRecordingPlayerListItem item)
    {
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        IsBusy = true;
        CanPlay = false;
        IsPlaying = false;
        _positionTimer.Stop();
        _playback.Stop();
        CleanupTempDecode();
        _allMarkerRows.Clear();
        MarkerRows.Clear();
        HasMarkers = false;
        MarkerCountText = "0";
        SelectedFormatBadge = item.FormatBadge;
        SelectedQsoCountText = "";
        ShowSelectedQsoBadge = false;
        Markers = null;
        Peaks = null;
        ShowBanner = false;
        BannerText = "";
        StatusText = _l.Get("RecordingPlayer.Status.Loading");
        HeaderTitle = item.Title;
        HeaderSubtitle = item.Subtitle;

        try
        {
            var stillRecording = string.Equals(
                _recording.ActiveOutputPath,
                item.AudioPath,
                StringComparison.OrdinalIgnoreCase);

            string wavPath = item.AudioPath;
            if (item.IsMp3)
            {
                StatusText = _l.Get("RecordingPlayer.Status.DecodingMp3");
                ShowBanner = true;
                BannerText = _l.Get("RecordingPlayer.Banner.DecodingMp3");
                var decode = await _decoder.DecodeToTempWavAsync(item.AudioPath, ct).ConfigureAwait(true);
                ct.ThrowIfCancellationRequested();
                if (!decode.Success || string.IsNullOrEmpty(decode.WavPath))
                {
                    BannerText = decode.Error ?? _l.Get("RecordingPlayer.Banner.FfmpegRequired");
                    ShowBanner = true;
                    StatusText = BannerText;
                    return;
                }

                _tempDecodePath = decode.WavPath;
                wavPath = decode.WavPath;
                ShowBanner = false;
            }

            var peaksTask = Task.Run(() => PassRecordingWavInfoReader.BuildPeaks(wavPath), ct);
            var info = await Task.Run(() => PassRecordingWavInfoReader.Read(wavPath), ct).ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();

            _playback.Open(wavPath);
            _loadedAudioPath = item.AudioPath;
            _loadedSidecar = PassRecordingSidecarStore.TryRead(item.AudioPath);
            DurationSeconds = info.Duration.TotalSeconds;
            PositionSeconds = 0;
            RefreshTransportLabels();

            var channelsLabel = info.Channels <= 1
                ? _l.Get("RecordingPlayer.Format.Mono")
                : _l.Get("RecordingPlayer.Format.Stereo");
            var container = item.IsMp3 ? "MP3" : "WAV";
            HeaderSubtitle = _l.Get(
                "RecordingPlayer.Header.Detail",
                FormatDuration(info.Duration),
                info.SampleRate,
                channelsLabel,
                container);

            _timeWindow = PassRecordingTimeAlignment.Resolve(
                _loadedSidecar,
                item.FileNameUtcMinute,
                info.Duration);

            await LoadMarkersAsync(item, ct).ConfigureAwait(true);
            Peaks = await peaksTask.ConfigureAwait(true);
            Markers = _allMarkerRows.Select(r => r.Marker).ToList();

            CanPlay = true;
            StatusText = "";

            var banners = new List<string>();
            if (stillRecording)
                banners.Add(_l.Get("RecordingPlayer.Banner.StillRecording"));
            if (_timeWindow.AlignmentApproximate)
                banners.Add(_l.Get("RecordingPlayer.Banner.Approximate"));
            if (_loadedSidecar is { DroppedFrameCount: > 0 })
                banners.Add(_l.Get("RecordingPlayer.Banner.DroppedFrames"));
            UpdateRadioOutputBanner(banners);
            if (banners.Count > 0)
            {
                BannerText = string.Join(" ", banners);
                ShowBanner = true;
            }
        }
        catch (OperationCanceledException)
        {
            // Newer selection cancelled this load.
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to load pass recording {Path}", item.AudioPath);
            BannerText = ex.Message;
            ShowBanner = true;
            StatusText = BannerText;
            CanPlay = false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task LoadMarkersAsync(PassRecordingPlayerListItem item, CancellationToken ct)
    {
        _allMarkerRows.Clear();
        MarkerRows.Clear();
        if (_timeWindow is null)
        {
            ApplyMarkerFilter();
            return;
        }

        IReadOnlyList<QsoRecord> qsos = [];
        var logbookId = _activeLogbook.ActiveLogbookId;
        if (logbookId is long id)
        {
            qsos = await _logbook.ListQsosAsync(
                id,
                _timeWindow.FromUtcInclusive,
                _timeWindow.ToUtcExclusive,
                ct).ConfigureAwait(true);
        }

        var markers = PassRecordingMarkerBuilder.Build(
            _timeWindow,
            _loadedSidecar,
            qsos,
            item.SatelliteDisplayName);

        foreach (var marker in markers)
        {
            var timeText = marker.BeforeRecording
                ? _l.Get("RecordingPlayer.Marker.BeforeRecording")
                : FormatMarkerTime(marker.SecondsFromStart ?? 0);
            var kind = marker.Kind switch
            {
                PassRecordingMarkerKind.PredictedAos => _l.Get("RecordingPlayer.Marker.Aos"),
                PassRecordingMarkerKind.PredictedLos => _l.Get("RecordingPlayer.Marker.Los"),
                PassRecordingMarkerKind.Transmitter => _l.Get("RecordingPlayer.Marker.Transmitter"),
                _ => _l.Get("RecordingPlayer.Marker.Qso")
            };
            var title = marker.Kind switch
            {
                PassRecordingMarkerKind.PredictedAos => _l.Get("RecordingPlayer.Marker.PredictedAos"),
                PassRecordingMarkerKind.PredictedLos => _l.Get("RecordingPlayer.Marker.PredictedLos"),
                _ => marker.Title
            };

            _allMarkerRows.Add(new PassRecordingMarkerRow
            {
                Marker = marker,
                TimeText = timeText,
                KindText = kind,
                Title = title,
                Detail = marker.Detail,
                CanSeek = !marker.BeforeRecording && marker.SecondsFromStart is >= 0
            });
        }

        var qsoCount = _allMarkerRows.Count(r => r.IsQso);
        ShowSelectedQsoBadge = qsoCount > 0;
        SelectedQsoCountText = qsoCount == 1
            ? _l.Get("RecordingPlayer.QsoCount.One")
            : _l.Get("RecordingPlayer.QsoCount.Many", qsoCount);

        ApplyMarkerFilter();
    }

    private void ApplyMarkerFilter()
    {
        MarkerRows.Clear();
        foreach (var row in _allMarkerRows)
        {
            if (ShowQsoMarkersOnly && !row.IsQso)
                continue;
            MarkerRows.Add(row);
        }

        MarkerCountText = MarkerRows.Count.ToString();
        HasMarkers = MarkerRows.Count > 0;
    }

    private void UpdateRadioOutputBanner(List<string>? banners = null)
    {
        banners ??= [];
        var settings = _settings.Current.PassRecording ?? new PassRecordingSettings();
        var playbackName = string.IsNullOrWhiteSpace(_playback.OutputDeviceName)
            ? settings.PlaybackDeviceDisplayName
            : _playback.OutputDeviceName;
        var transmitNames = new[]
        {
            _settings.Current.Ft4?.OutputDeviceDisplayName,
            _settings.Current.Ft4?.OutputDeviceId,
            _settings.Current.Terminal?.BuiltIn?.OutputDeviceDisplayName,
            _settings.Current.Terminal?.BuiltIn?.OutputDeviceId
        };

        if (PassRecordingOutputWarning.ShouldWarn(
                playbackName,
                settings.DeviceDisplayName.Length > 0 ? settings.DeviceDisplayName : settings.DeviceId,
                transmitNames))
        {
            banners.Add(_l.Get("RecordingPlayer.Banner.RadioOutput"));
        }

        if (banners.Count > 0)
        {
            BannerText = string.Join(" ", banners);
            ShowBanner = true;
        }
    }

    private void RefreshOutputDeviceText()
    {
        var settings = _settings.Current.PassRecording ?? new PassRecordingSettings();
        OutputDeviceText = string.IsNullOrWhiteSpace(settings.PlaybackDeviceDisplayName)
            && string.IsNullOrWhiteSpace(settings.PlaybackDeviceId)
            ? _l.Get("RecordingPlayer.Output.Default")
            : _l.Get(
                "RecordingPlayer.Output.Named",
                string.IsNullOrWhiteSpace(settings.PlaybackDeviceDisplayName)
                    ? settings.PlaybackDeviceId
                    : settings.PlaybackDeviceDisplayName);
    }

    private void RebuildFilterOptions(string? previousSatelliteKey, DateOnly? previousDay)
    {
        _suppressFilterApply = true;
        try
        {
            SatelliteFilterOptions.Clear();
            var allSats = new PassRecordingSatelliteFilterOption(_l.Get("RecordingPlayer.Filter.AllSatellites"), null);
            SatelliteFilterOptions.Add(allSats);
            foreach (var name in _allRecordings
                         .Select(r => r.SatelliteDisplayName)
                         .Where(n => !string.IsNullOrWhiteSpace(n))
                         .Distinct(StringComparer.OrdinalIgnoreCase)
                         .OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                SatelliteFilterOptions.Add(new PassRecordingSatelliteFilterOption(name, name));
            }

            SelectedSatelliteFilter = SatelliteFilterOptions.FirstOrDefault(o =>
                    string.Equals(o.SatelliteKey, previousSatelliteKey, StringComparison.OrdinalIgnoreCase))
                ?? allSats;

            DayFilterOptions.Clear();
            var allDays = new PassRecordingDayFilterOption(_l.Get("RecordingPlayer.Filter.AllDays"), null);
            DayFilterOptions.Add(allDays);
            foreach (var day in _allRecordings
                         .Where(r => r.DayUtc is not null)
                         .Select(r => r.DayUtc!.Value)
                         .Distinct()
                         .OrderByDescending(d => d))
            {
                DayFilterOptions.Add(new PassRecordingDayFilterOption($"{day:dd MMM yyyy} UTC", day));
            }

            SelectedDayFilter = DayFilterOptions.FirstOrDefault(o => o.DayUtc == previousDay) ?? allDays;
        }
        finally
        {
            _suppressFilterApply = false;
        }
    }

    private void ApplyFilters(string? preserveSelectionPath)
    {
        IEnumerable<PassRecordingPlayerListItem> query = _allRecordings;
        if (SelectedSatelliteFilter?.SatelliteKey is { } satKey)
        {
            query = query.Where(r =>
                string.Equals(r.SatelliteDisplayName, satKey, StringComparison.OrdinalIgnoreCase));
        }

        if (SelectedDayFilter?.DayUtc is { } day)
            query = query.Where(r => r.DayUtc == day);

        var q = SearchQuery.Trim();
        if (q.Length > 0)
        {
            query = query.Where(r =>
                r.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                || r.Subtitle.Contains(q, StringComparison.OrdinalIgnoreCase)
                || Path.GetFileName(r.AudioPath).Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        var filtered = query.ToList();
        var previous = SelectedRecording;
        Recordings.Clear();
        foreach (var item in filtered)
            Recordings.Add(item);

        RecordingCountText = Recordings.Count.ToString();
        HasRecordings = Recordings.Count > 0;

        if (filtered.Count == 0)
        {
            SelectedRecording = null;
            if (_allRecordings.Count > 0)
                StatusText = FilterEmptyText;
            return;
        }

        StatusText = "";
        PassRecordingPlayerListItem? next = null;
        if (!string.IsNullOrEmpty(preserveSelectionPath))
        {
            next = filtered.FirstOrDefault(r =>
                string.Equals(r.AudioPath, preserveSelectionPath, StringComparison.OrdinalIgnoreCase));
        }

        next ??= filtered[0];
        if (!ReferenceEquals(previous, next)
            && !string.Equals(previous?.AudioPath, next.AudioPath, StringComparison.OrdinalIgnoreCase))
            SelectedRecording = next;
        else if (SelectedRecording is null)
            SelectedRecording = next;
    }

    private void ClearLoaded()
    {
        _playback.Stop();
        CleanupTempDecode();
        _loadedAudioPath = null;
        _loadedSidecar = null;
        _timeWindow = null;
        HeaderTitle = "";
        HeaderSubtitle = "";
        SelectedFormatBadge = "";
        SelectedQsoCountText = "";
        ShowSelectedQsoBadge = false;
        HasSelectedRecording = false;
        Peaks = null;
        Markers = null;
        _allMarkerRows.Clear();
        MarkerRows.Clear();
        MarkerCountText = "0";
        HasMarkers = false;
        CanPlay = false;
        IsPlaying = false;
        DurationSeconds = 0;
        PositionSeconds = 0;
        RefreshTransportLabels();
    }

    private void CleanupTempDecode()
    {
        if (string.IsNullOrEmpty(_tempDecodePath))
            return;
        try
        {
            if (File.Exists(_tempDecodePath))
                File.Delete(_tempDecodePath);
        }
        catch
        {
            // Temp file.
        }

        _tempDecodePath = null;
    }

    private void RefreshTransportLabels()
    {
        PositionText = FormatClock(PositionSeconds);
        DurationText = FormatClock(DurationSeconds);
    }

    private static string FormatClock(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0)
            seconds = 0;
        var span = TimeSpan.FromSeconds(seconds);
        return span.TotalHours >= 1
            ? span.ToString(@"h\:mm\:ss")
            : span.ToString(@"mm\:ss");
    }

    private static string FormatDuration(TimeSpan span)
    {
        if (span.TotalHours >= 1)
            return $"{(int)span.TotalHours} h {span.Minutes} min {span.Seconds} s";
        if (span.TotalMinutes >= 1)
            return $"{(int)span.TotalMinutes} min {span.Seconds} s";
        return $"{span.Seconds} s";
    }

    private static string FormatMarkerTime(double seconds)
    {
        if (seconds < 0)
            seconds = 0;
        var span = TimeSpan.FromSeconds(seconds);
        return span.ToString(@"hh\:mm\:ss");
    }
}
