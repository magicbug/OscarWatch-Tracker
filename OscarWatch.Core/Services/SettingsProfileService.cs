using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using OscarWatch.Core.Models;

namespace OscarWatch.Core.Services;

/// <summary>
/// Named full settings snapshots. Live settings stay in <c>settings.json</c>;
/// each profile is a copy under <c>profiles/</c>, listed in <c>profiles.json</c>.
/// </summary>
public sealed class SettingsProfileService : ISettingsProfileService
{
    private static readonly JsonSerializerOptions IndexJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly SettingsService _settings;
    private readonly SettingsProfileHostOptions _host;
    private readonly string _dataDirectory;
    private readonly string _indexPath;
    private readonly string _profilesDirectory;
    private readonly object _gate = new();
    private SettingsProfileIndex _index = new();
    private bool _initialized;
    private bool _suppressSnapshot;
    private string? _boundProfileId;

    public SettingsProfileService(ISettingsService settings)
        : this(settings, null)
    {
    }

    public SettingsProfileService(ISettingsService settings, SettingsProfileHostOptions? host)
    {
        _settings = settings as SettingsService
            ?? throw new ArgumentException("Settings profiles require SettingsService.", nameof(settings));
        _host = host ?? new SettingsProfileHostOptions();
        _dataDirectory = _host.DataDirectory
            ?? Path.GetDirectoryName(_settings.SettingsPath)
            ?? throw new InvalidOperationException("Settings path has no directory.");
        _indexPath = Path.Combine(_dataDirectory, "profiles.json");
        _profilesDirectory = Path.Combine(_dataDirectory, "profiles");
        _boundProfileId = _host.BoundProfileId;
        _settings.Saved += OnLiveSettingsSaved;
    }

    private string CurrentProfileId =>
        _host.Sidecar
            ? (_boundProfileId ?? _index.ActiveProfileId)
            : _index.ActiveProfileId;

    public IReadOnlyList<SettingsProfileEntry> Profiles
    {
        get
        {
            lock (_gate)
            {
                ReloadIndexUnlocked();
                return _index.Profiles.Select(CloneEntry).ToList();
            }
        }
    }

    public string ActiveProfileId
    {
        get
        {
            lock (_gate)
                return CurrentProfileId;
        }
    }

    public string ActiveProfileName
    {
        get
        {
            lock (_gate)
                return FindEntry(CurrentProfileId)?.Name ?? "";
        }
    }

    public bool HasMultipleProfiles
    {
        get
        {
            lock (_gate)
                return _index.Profiles.Count > 1;
        }
    }

    public event Action? Changed;

    public void EnsureInitialized()
    {
        var promotePlannerStations = false;
        lock (_gate)
        {
            Directory.CreateDirectory(_dataDirectory);
            Directory.CreateDirectory(_profilesDirectory);

            if (!_settings.CanPersist)
            {
                _initialized = true;
            }
            else if (_host.Sidecar)
            {
                if (!TryLoadIndex(out var loaded) || loaded.Profiles.Count == 0)
                    throw new SettingsProfileException(SettingsProfileError.NotFound, "That profile was not found.");

                _index = loaded;
                NormalizeIndex();
                if (FindEntry(CurrentProfileId) is null)
                    throw new SettingsProfileException(SettingsProfileError.NotFound, "That profile was not found.");

                _initialized = true;
            }
            else
            {
                if (!TryLoadIndex(out var loaded) || loaded.Profiles.Count == 0)
                {
                    CreateFirstProfileFromLiveSettings();
                }
                else
                {
                    _index = loaded;
                    NormalizeIndex();
                    if (!(_settings.CreatedMissingFile && TryRestoreLiveSettingsFromActiveProfile()))
                        RefreshActiveSnapshotFromLiveSettings();
                }

                promotePlannerStations = !_initialized;
                _initialized = true;
            }
        }

        if (promotePlannerStations)
            PromoteExtraPlannerStations();

        Changed?.Invoke();
    }

    public SettingsProfileSummary GetSummary(string profileId)
    {
        lock (_gate)
        {
            ReloadIndexUnlocked();
            var entry = RequireEntry(profileId);
            var snapshot = TryReadSnapshot(entry) ?? new AppSettings();
            return ToSummary(entry, snapshot, entry.Id == CurrentProfileId);
        }
    }

    public SettingsProfileSummary GetActiveSummary()
    {
        lock (_gate)
        {
            var entry = FindEntry(CurrentProfileId);
            if (entry is null)
            {
                return ToSummary(
                    new SettingsProfileEntry { Name = DefaultProfileName(_settings.Current) },
                    _settings.Current,
                    isActive: true);
            }

            return ToSummary(entry, _settings.Current, isActive: true);
        }
    }

    public AppSettings GetProfileSettings(string profileId)
    {
        EnsureInitialized();
        lock (_gate)
        {
            var entry = RequireEntry(profileId);
            var source = entry.Id == CurrentProfileId
                ? _settings.Current
                : ReadSnapshotSettings(entry);
            return CloneSettings(source);
        }
    }

    public void UpdateProfileStation(string profileId, GroundStation station)
    {
        EnsureInitialized();
        EnsureCanPersist();
        ArgumentNullException.ThrowIfNull(station);

        lock (_gate)
        {
            EnsureInitializedUnlocked();
            var entry = RequireEntry(profileId);
            if (entry.Id == CurrentProfileId)
            {
                ApplyStation(_settings.Current, station);
                _settings.SyncActiveStationFromGroundStation();
            }
            else
            {
                var snapshot = ReadSnapshotSettings(entry);
                ApplyStation(snapshot, station);
                WriteSnapshot(entry.File, SettingsService.Serialize(snapshot));
            }
        }

        if (string.Equals(profileId, ActiveProfileId, StringComparison.Ordinal))
            _settings.RequestSave();

        Changed?.Invoke();
    }

    public string CreateFresh(string name)
    {
        EnsureInitialized();
        var normalized = RequireUniqueName(name);
        EnsureCanPersist();
        var id = NewId();
        var file = id + ".json";
        WriteSnapshot(file, SettingsService.Serialize(CreateFactorySettings()));

        lock (_gate)
        {
            EnsureInitializedUnlocked();
            ReloadIndexUnlocked();
            _index.Profiles.Add(new SettingsProfileEntry { Id = id, Name = normalized, File = file });
            WriteIndexUnlocked();
        }

        Changed?.Invoke();
        return id;
    }

    public string Clone(string sourceProfileId, string name)
    {
        EnsureInitialized();
        var normalized = RequireUniqueName(name);
        EnsureCanPersist();

        string json;
        lock (_gate)
        {
            EnsureInitializedUnlocked();
            ReloadIndexUnlocked();
            var source = RequireEntry(sourceProfileId);
            if (source.Id == CurrentProfileId)
                json = _settings.SerializeCurrent();
            else
                json = ReadSnapshotJson(source);
        }

        var id = NewId();
        var file = id + ".json";
        WriteSnapshot(file, json);

        lock (_gate)
        {
            ReloadIndexUnlocked();
            _index.Profiles.Add(new SettingsProfileEntry { Id = id, Name = normalized, File = file });
            WriteIndexUnlocked();
        }

        Changed?.Invoke();
        return id;
    }

    public void Rename(string profileId, string name)
    {
        EnsureInitialized();
        var normalized = RequireUniqueName(name, exceptProfileId: profileId);
        EnsureCanPersist();

        lock (_gate)
        {
            EnsureInitializedUnlocked();
            ReloadIndexUnlocked();
            var entry = RequireEntry(profileId);
            entry.Name = normalized;
            WriteIndexUnlocked();
        }

        Changed?.Invoke();
    }

    public void Delete(string profileId)
    {
        EnsureInitialized();
        EnsureCanPersist();

        lock (_gate)
        {
            EnsureInitializedUnlocked();
            ReloadIndexUnlocked();
            if (_index.Profiles.Count <= 1)
                throw new SettingsProfileException(SettingsProfileError.LastProfile, "The last remaining profile cannot be deleted.");

            var entry = RequireEntry(profileId);
            if (entry.Id == CurrentProfileId)
                throw new SettingsProfileException(SettingsProfileError.LastProfile, "Switch to another profile before deleting the active profile.");
            if (_host.IsProfileOpenElsewhere?.Invoke(entry.Id) == true)
                throw new SettingsProfileException(SettingsProfileError.InUse, "That profile is already open in another OscarWatch window.");

            _index.Profiles.Remove(entry);
            WriteIndexUnlocked();
            TryDeleteSnapshot(entry);
        }

        Changed?.Invoke();
    }

    public async Task SwitchAsync(string profileId, CancellationToken cancellationToken = default)
    {
        EnsureInitialized();
        EnsureCanPersist();
        await _settings.FlushAsync(cancellationToken).ConfigureAwait(false);

        AppSettings incoming;
        lock (_gate)
        {
            EnsureInitializedUnlocked();
            ReloadIndexUnlocked();
            var target = RequireEntry(profileId);
            if (target.Id == CurrentProfileId)
                return;
            if (_host.IsProfileOpenElsewhere?.Invoke(target.Id) == true)
                throw new SettingsProfileException(SettingsProfileError.InUse, "That profile is already open in another OscarWatch window.");

            WriteCurrentSnapshotUnlocked();
            incoming = ReadSnapshotSettings(target);
            if (_host.Sidecar)
            {
                _boundProfileId = target.Id;
            }
            else
            {
                _index.ActiveProfileId = target.Id;
                WriteIndexUnlocked();
            }
        }

        _suppressSnapshot = true;
        try
        {
            await _settings.ReplaceAndSaveAsync(incoming, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _suppressSnapshot = false;
        }

        lock (_gate)
            WriteCurrentSnapshotUnlocked();

        Changed?.Invoke();
    }

    public static string DefaultProfileName(AppSettings settings)
    {
        var display = settings.GroundStation?.DisplayName?.Trim();
        return string.IsNullOrWhiteSpace(display) ? "Default" : display;
    }

    public static string DescribeRadio(RigSettings? rig)
    {
        if (rig is null || !rig.Enabled)
            return "none";

        if (rig.DualRadioEnabled)
        {
            var down = DescribeRigType(rig.Downlink?.Type ?? RigType.None);
            var up = DescribeRigType(rig.Uplink?.Type ?? RigType.None);
            return down + " + " + up;
        }

        return DescribeRigType(rig.Type);
    }

    private void OnLiveSettingsSaved()
    {
        if (_suppressSnapshot || !_initialized || !_settings.CanPersist)
            return;

        try
        {
            lock (_gate)
            {
                if (_index.Profiles.Count == 0)
                    return;
                WriteCurrentSnapshotUnlocked();
            }
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("OscarWatch could not update the active settings profile: {0}", ex.Message);
        }
    }

    private void CreateFirstProfileFromLiveSettings()
    {
        var id = NewId();
        var file = id + ".json";
        var name = DefaultProfileName(_settings.Current);
        _index = new SettingsProfileIndex
        {
            ActiveProfileId = id,
            Profiles = [new SettingsProfileEntry { Id = id, Name = name, File = file }]
        };
        WriteSnapshot(file, _settings.SerializeCurrent());
        WriteIndexUnlocked();
    }

    private void RefreshActiveSnapshotFromLiveSettings()
    {
        var active = FindEntry(_index.ActiveProfileId) ?? _index.Profiles[0];
        _index.ActiveProfileId = active.Id;
        WriteSnapshot(active.File, _settings.SerializeCurrent());
        WriteIndexUnlocked();
    }

    private bool TryRestoreLiveSettingsFromActiveProfile()
    {
        var active = FindEntry(_index.ActiveProfileId) ?? _index.Profiles.FirstOrDefault();
        if (active is null)
            return false;

        try
        {
            var json = ReadSnapshotJson(active);
            if (!SettingsService.TryParse(json, out _, out _))
                return false;

            SettingsService.WriteAtomic(_settings.SettingsPath, json);
            _settings.Load();
            RefreshActiveSnapshotFromLiveSettings();
            return true;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("OscarWatch could not restore the active settings profile: {0}", ex.Message);
            return false;
        }
    }

    private void NormalizeIndex()
    {
        _index.Profiles ??= [];
        foreach (var entry in _index.Profiles)
        {
            if (string.IsNullOrWhiteSpace(entry.Id))
                entry.Id = NewId();
            if (string.IsNullOrWhiteSpace(entry.File))
                entry.File = entry.Id + ".json";
            if (string.IsNullOrWhiteSpace(entry.Name))
                entry.Name = "Default";
        }

        if (_index.Profiles.Count == 0)
            return;

        if (FindEntry(_index.ActiveProfileId) is null)
            _index.ActiveProfileId = _index.Profiles[0].Id;
    }

    private void ReloadIndexUnlocked()
    {
        if (!_initialized || !TryLoadIndex(out var loaded) || loaded.Profiles.Count == 0)
            return;

        var current = CurrentProfileId;
        _index = loaded;
        NormalizeIndex();
        if (_host.Sidecar && FindEntry(current) is not null)
            _boundProfileId = current;
    }

    private bool TryLoadIndex(out SettingsProfileIndex index)
    {
        index = new SettingsProfileIndex();
        try
        {
            if (!File.Exists(_indexPath))
                return false;

            var parsed = JsonSerializer.Deserialize<SettingsProfileIndex>(File.ReadAllText(_indexPath), IndexJsonOptions);
            if (parsed?.Profiles is null)
                return false;

            index = parsed;
            return true;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("OscarWatch could not read profiles.json: {0}", ex.Message);
            return false;
        }
    }

    private void WriteCurrentSnapshotUnlocked()
    {
        var active = FindEntry(CurrentProfileId);
        if (active is null)
            return;

        WriteSnapshot(active.File, _settings.SerializeCurrent());
    }

    private void WriteSnapshot(string file, string json)
    {
        Directory.CreateDirectory(_profilesDirectory);
        SettingsService.WriteAtomic(Path.Combine(_profilesDirectory, file), json);
    }

    private AppSettings ReadSnapshotSettings(SettingsProfileEntry entry)
    {
        var json = ReadSnapshotJson(entry);
        if (!SettingsService.TryParse(json, out var settings, out var error))
        {
            throw new SettingsProfileException(
                SettingsProfileError.Unreadable,
                string.IsNullOrWhiteSpace(error)
                    ? "The profile file could not be read."
                    : "The profile file could not be read (" + error + ").");
        }

        return settings;
    }

    private string ReadSnapshotJson(SettingsProfileEntry entry)
    {
        var path = Path.Combine(_profilesDirectory, entry.File);
        if (!File.Exists(path))
        {
            throw new SettingsProfileException(
                SettingsProfileError.Unreadable,
                "The profile file is missing.");
        }

        return File.ReadAllText(path);
    }

    private AppSettings? TryReadSnapshot(SettingsProfileEntry entry)
    {
        try
        {
            return ReadSnapshotSettings(entry);
        }
        catch
        {
            return null;
        }
    }

    private void WriteIndexUnlocked()
    {
        var json = JsonSerializer.Serialize(_index, IndexJsonOptions);
        WriteIndexAtomic(_indexPath, json);
    }

    private static void WriteIndexAtomic(string path, string contents)
    {
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var tempPath = path + ".tmp";
        File.WriteAllText(tempPath, contents);
        if (File.Exists(path))
            File.Replace(tempPath, path, path + ".bak", ignoreMetadataErrors: true);
        else
            File.Move(tempPath, path);
    }

    private void TryDeleteSnapshot(SettingsProfileEntry entry)
    {
        try
        {
            var path = Path.Combine(_profilesDirectory, entry.File);
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("OscarWatch could not delete profile file {0}: {1}", entry.File, ex.Message);
        }
    }

    private string RequireUniqueName(string name, string? exceptProfileId = null)
    {
        var normalized = (name ?? "").Trim();
        if (normalized.Length == 0)
            throw new SettingsProfileException(SettingsProfileError.NameRequired, "Enter a profile name.");

        lock (_gate)
        {
            if (_index.Profiles.Any(p =>
                    !string.Equals(p.Id, exceptProfileId, StringComparison.Ordinal)
                    && string.Equals(p.Name, normalized, StringComparison.OrdinalIgnoreCase)))
            {
                throw new SettingsProfileException(SettingsProfileError.NameDuplicate, "A profile with that name already exists.");
            }
        }

        return normalized;
    }

    private SettingsProfileEntry RequireEntry(string profileId)
    {
        var entry = FindEntry(profileId);
        if (entry is null)
            throw new SettingsProfileException(SettingsProfileError.NotFound, "That profile was not found.");
        return entry;
    }

    private SettingsProfileEntry? FindEntry(string profileId) =>
        _index.Profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.Ordinal));

    private void EnsureInitializedUnlocked()
    {
        if (!_initialized)
            throw new InvalidOperationException("Settings profiles have not been initialised.");
    }

    private void EnsureCanPersist()
    {
        if (!_settings.CanPersist)
        {
            throw new SettingsProfileException(
                SettingsProfileError.PersistBlocked,
                _settings.LoadError ?? "Settings cannot be saved.");
        }
    }

    private static SettingsProfileSummary ToSummary(SettingsProfileEntry entry, AppSettings settings, bool isActive) =>
        new()
        {
            Id = entry.Id,
            Name = entry.Name,
            Callsign = settings.GroundStation?.Callsign ?? "",
            GridSquare = settings.GroundStation?.GridSquare ?? "",
            DisplayName = settings.GroundStation?.DisplayName ?? "",
            RadioLabel = DescribeRadio(settings.Rig),
            CloudlogEnabled = settings.Cloudlog?.Enabled == true,
            RotatorEnabled = settings.Rotator?.Enabled == true,
            UiLanguage = settings.UiLanguage ?? "en-GB",
            IsActive = isActive
        };

    private static AppSettings CreateFactorySettings()
    {
        var fresh = new AppSettings();
        var json = SettingsService.Serialize(fresh);
        return SettingsService.TryParse(json, out var parsed, out _) ? parsed : fresh;
    }

    private static string DescribeRigType(RigType type) => type switch
    {
        RigType.None => "none",
        RigType.IcomIc910 => "IC-910",
        RigType.IcomIc9100 => "IC-9100",
        RigType.IcomIc9700 => "IC-9700",
        RigType.IcomIc821h => "IC-821H",
        RigType.IcomIc820 => "IC-820",
        RigType.IcomIc705 => "IC-705",
        RigType.IcomIc7300 => "IC-7300",
        RigType.IcomIc905 => "IC-905",
        RigType.IcomIc7100 => "IC-7100",
        RigType.IcomId5200 => "ID-5200",
        RigType.IcomIc706 => "IC-706",
        RigType.IcomIc706Mkii => "IC-706MkII",
        RigType.IcomIc706MkiiG => "IC-706MkIIG",
        RigType.YaesuFt847 => "FT-847",
        RigType.YaesuFt817 => "FT-817",
        RigType.YaesuFt818 => "FT-818",
        RigType.YaesuFt991 => "FT-991",
        RigType.YaesuFt991a => "FT-991A",
        RigType.YaesuFtx1 => "FTX-1",
        RigType.YaesuFt857 => "FT-857",
        RigType.KenwoodTs2000 => "TS-2000",
        RigType.KenwoodTs790 => "TS-790",
        RigType.KenwoodThD74 => "TH-D74",
        RigType.KenwoodThD75 => "TH-D75",
        RigType.KenwoodTs990s => "TS-990S",
        RigType.KenwoodTs890s => "TS-890S",
        RigType.KenwoodTs590s => "TS-590S",
        RigType.KenwoodTs590sg => "TS-590SG",
        RigType.SdrRigCtlTcp => "SDR",
        RigType.SdrConsole => "SDR Console",
        RigType.FlexSmartSdr => "FlexRadio",
        RigType.Dummy => "Dummy",
        _ => type.ToString()
    };

    private static AppSettings CloneSettings(AppSettings settings)
    {
        var json = SettingsService.Serialize(settings);
        return SettingsService.TryParse(json, out var parsed, out _) ? parsed : settings;
    }

    private void PromoteExtraPlannerStations()
    {
        if (!_settings.CanPersist)
            return;

        List<(string SourceId, GroundStation Station, string Name)> extras;
        lock (_gate)
        {
            extras = [];
            foreach (var entry in _index.Profiles.ToList())
            {
                AppSettings? snapshot;
                if (entry.Id == CurrentProfileId)
                    snapshot = _settings.Current;
                else
                    snapshot = TryReadSnapshot(entry);

                if (snapshot is null)
                    continue;

                EnsureSavedStations(snapshot);
                foreach (var station in snapshot.SavedStations)
                {
                    if (string.Equals(station.Id, snapshot.ActiveStationId, StringComparison.Ordinal))
                        continue;

                    extras.Add((
                        entry.Id,
                        station.ToGroundStation(),
                        string.IsNullOrWhiteSpace(station.DisplayName)
                            ? (string.IsNullOrWhiteSpace(station.GridSquare) ? "Portable" : station.GridSquare)
                            : station.DisplayName.Trim()));
                }
            }
        }

        foreach (var extra in extras)
        {
            if (ProfileAlreadyHasStation(extra.Station, extra.Name))
                continue;

            var id = Clone(extra.SourceId, UniqueProfileName(extra.Name));
            UpdateProfileStation(id, extra.Station);
        }

        PruneSavedStationsToActive();
    }

    private bool ProfileAlreadyHasStation(GroundStation station, string name)
    {
        lock (_gate)
        {
            foreach (var entry in _index.Profiles)
            {
                if (!string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase))
                    continue;

                var snapshot = entry.Id == CurrentProfileId
                    ? _settings.Current
                    : TryReadSnapshot(entry);
                if (snapshot is null)
                    continue;

                if (SameSite(snapshot.GroundStation, station))
                    return true;
            }
        }

        return false;
    }

    private string UniqueProfileName(string desired)
    {
        var baseName = string.IsNullOrWhiteSpace(desired) ? "Portable" : desired.Trim();
        lock (_gate)
        {
            if (_index.Profiles.All(p => !string.Equals(p.Name, baseName, StringComparison.OrdinalIgnoreCase)))
                return baseName;

            for (var i = 2; i < 1000; i++)
            {
                var candidate = baseName + " " + i;
                if (_index.Profiles.All(p => !string.Equals(p.Name, candidate, StringComparison.OrdinalIgnoreCase)))
                    return candidate;
            }
        }

        return baseName + " " + Guid.NewGuid().ToString("N")[..6];
    }

    private void PruneSavedStationsToActive()
    {
        var liveChanged = false;
        lock (_gate)
        {
            foreach (var entry in _index.Profiles)
            {
                if (entry.Id == CurrentProfileId)
                {
                    if (KeepSingleSavedStation(_settings.Current))
                        liveChanged = true;
                    continue;
                }

                var snapshot = TryReadSnapshot(entry);
                if (snapshot is null || !KeepSingleSavedStation(snapshot))
                    continue;

                WriteSnapshot(entry.File, SettingsService.Serialize(snapshot));
            }
        }

        if (liveChanged)
            _settings.RequestSave();
    }

    private static bool KeepSingleSavedStation(AppSettings settings)
    {
        EnsureSavedStations(settings);
        var keep = settings.SavedStations.FirstOrDefault(s => s.Id == settings.ActiveStationId)
            ?? settings.SavedStations[0];
        var changed = settings.SavedStations.Count != 1
            || !string.Equals(settings.ActiveStationId, keep.Id, StringComparison.Ordinal);
        settings.SavedStations = [keep];
        settings.ActiveStationId = keep.Id;
        keep.DisplayName = settings.GroundStation.DisplayName;
        keep.Callsign = settings.GroundStation.Callsign;
        keep.LatitudeDeg = settings.GroundStation.LatitudeDeg;
        keep.LongitudeDeg = settings.GroundStation.LongitudeDeg;
        keep.AltitudeMetersAsl = settings.GroundStation.AltitudeMetersAsl;
        keep.GridSquare = settings.GroundStation.GridSquare;
        keep.HorizonMask = settings.GroundStation.HorizonMask?.Clone() ?? new HorizonMask();
        return changed;
    }

    private static void EnsureSavedStations(AppSettings settings)
    {
        settings.SavedStations ??= [];
        if (settings.SavedStations.Count == 0)
        {
            var home = StationProfile.FromGroundStation(settings.GroundStation);
            settings.SavedStations.Add(home);
            settings.ActiveStationId = home.Id;
        }

        if (string.IsNullOrWhiteSpace(settings.ActiveStationId))
            settings.ActiveStationId = settings.SavedStations[0].Id;
    }

    private static bool SameSite(GroundStation? left, GroundStation right) =>
        left is not null
        && Math.Abs(left.LatitudeDeg - right.LatitudeDeg) < 0.000001
        && Math.Abs(left.LongitudeDeg - right.LongitudeDeg) < 0.000001
        && string.Equals(left.GridSquare, right.GridSquare, StringComparison.OrdinalIgnoreCase);

    private static void ApplyStation(AppSettings settings, GroundStation station)
    {
        settings.GroundStation = new GroundStation
        {
            DisplayName = station.DisplayName,
            Callsign = station.Callsign,
            LatitudeDeg = station.LatitudeDeg,
            LongitudeDeg = station.LongitudeDeg,
            AltitudeMetersAsl = station.AltitudeMetersAsl,
            GridSquare = station.GridSquare,
            HorizonMask = station.HorizonMask?.Clone() ?? new HorizonMask()
        };

        KeepSingleSavedStation(settings);
        var active = settings.SavedStations.FirstOrDefault(s => s.Id == settings.ActiveStationId)
            ?? settings.SavedStations.FirstOrDefault();
        if (active is null)
            return;

        active.DisplayName = settings.GroundStation.DisplayName;
        active.Callsign = settings.GroundStation.Callsign;
        active.LatitudeDeg = settings.GroundStation.LatitudeDeg;
        active.LongitudeDeg = settings.GroundStation.LongitudeDeg;
        active.AltitudeMetersAsl = settings.GroundStation.AltitudeMetersAsl;
        active.GridSquare = settings.GroundStation.GridSquare;
        active.HorizonMask = settings.GroundStation.HorizonMask?.Clone() ?? new HorizonMask();
        settings.ActiveStationId = active.Id;
    }

    private static SettingsProfileEntry CloneEntry(SettingsProfileEntry entry) =>
        new() { Id = entry.Id, Name = entry.Name, File = entry.File };

    private static string NewId() => Guid.NewGuid().ToString("N");
}
