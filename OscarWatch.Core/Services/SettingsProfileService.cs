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
    private readonly string _dataDirectory;
    private readonly string _indexPath;
    private readonly string _profilesDirectory;
    private readonly object _gate = new();
    private SettingsProfileIndex _index = new();
    private bool _initialized;
    private bool _suppressSnapshot;

    public SettingsProfileService(ISettingsService settings)
    {
        _settings = settings as SettingsService
            ?? throw new ArgumentException("Settings profiles require SettingsService.", nameof(settings));
        _dataDirectory = Path.GetDirectoryName(_settings.SettingsPath)
            ?? throw new InvalidOperationException("Settings path has no directory.");
        _indexPath = Path.Combine(_dataDirectory, "profiles.json");
        _profilesDirectory = Path.Combine(_dataDirectory, "profiles");
        _settings.Saved += OnLiveSettingsSaved;
    }

    public IReadOnlyList<SettingsProfileEntry> Profiles
    {
        get
        {
            lock (_gate)
                return _index.Profiles.Select(CloneEntry).ToList();
        }
    }

    public string ActiveProfileId
    {
        get
        {
            lock (_gate)
                return _index.ActiveProfileId;
        }
    }

    public string ActiveProfileName
    {
        get
        {
            lock (_gate)
                return FindEntry(_index.ActiveProfileId)?.Name ?? "";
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
        lock (_gate)
        {
            Directory.CreateDirectory(_dataDirectory);
            Directory.CreateDirectory(_profilesDirectory);

            if (!_settings.CanPersist)
            {
                _initialized = true;
                return;
            }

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

            _initialized = true;
        }

        Changed?.Invoke();
    }

    public SettingsProfileSummary GetSummary(string profileId)
    {
        lock (_gate)
        {
            var entry = RequireEntry(profileId);
            var snapshot = TryReadSnapshot(entry) ?? new AppSettings();
            return ToSummary(entry, snapshot, entry.Id == _index.ActiveProfileId);
        }
    }

    public SettingsProfileSummary GetActiveSummary()
    {
        lock (_gate)
        {
            var entry = FindEntry(_index.ActiveProfileId);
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
            var source = RequireEntry(sourceProfileId);
            if (source.Id == _index.ActiveProfileId)
                json = _settings.SerializeCurrent();
            else
                json = ReadSnapshotJson(source);
        }

        var id = NewId();
        var file = id + ".json";
        WriteSnapshot(file, json);

        lock (_gate)
        {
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
            if (_index.Profiles.Count <= 1)
                throw new SettingsProfileException(SettingsProfileError.LastProfile, "The last remaining profile cannot be deleted.");

            var entry = RequireEntry(profileId);
            if (entry.Id == _index.ActiveProfileId)
                throw new SettingsProfileException(SettingsProfileError.LastProfile, "Switch to another profile before deleting the active profile.");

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
            var target = RequireEntry(profileId);
            if (target.Id == _index.ActiveProfileId)
                return;

            WriteActiveSnapshotUnlocked();
            incoming = ReadSnapshotSettings(target);
            _index.ActiveProfileId = target.Id;
            WriteIndexUnlocked();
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
            WriteActiveSnapshotUnlocked();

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
                WriteActiveSnapshotUnlocked();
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

    private void WriteActiveSnapshotUnlocked()
    {
        var active = FindEntry(_index.ActiveProfileId);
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
        RigType.IcomIc705 => "IC-705",
        RigType.IcomIc7300 => "IC-7300",
        RigType.IcomIc905 => "IC-905",
        RigType.IcomIc7100 => "IC-7100",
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
        RigType.FlexSmartSdr => "FlexRadio",
        RigType.Dummy => "Dummy",
        _ => type.ToString()
    };

    private static SettingsProfileEntry CloneEntry(SettingsProfileEntry entry) =>
        new() { Id = entry.Id, Name = entry.Name, File = entry.File };

    private static string NewId() => Guid.NewGuid().ToString("N");
}
