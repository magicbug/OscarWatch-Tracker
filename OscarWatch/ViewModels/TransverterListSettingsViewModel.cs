using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;
using OscarWatch.Localization;

namespace OscarWatch.ViewModels;

public sealed record TransverterPresetOption(TransverterPreset? Preset, string Label);

public sealed record TransverterSideOption(TransverterLoSide Value, string Label);

/// <summary>Converter list for one receive or transmit leg in Settings → Radio.</summary>
public sealed partial class TransverterListSettingsViewModel : ObservableObject
{
    private readonly ILocalizationService _l;
    private readonly bool _singleRadioUplink;
    private bool _loading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAvailable), nameof(ShowSdrHint))]
    private RigType _rigType = RigType.None;

    [ObservableProperty]
    private bool _useConverters;

    public TransverterListSettingsViewModel(ILocalizationService localization, string enableKey, bool singleRadioUplink = false)
    {
        _l = localization;
        _singleRadioUplink = singleRadioUplink;
        EnableLabel = _l.Get(enableKey);
        Presets =
        [
            new(null, _l.Get("Settings.Radio.Transverter.Custom")),
            .. TransverterPreset.All.Select(p => new TransverterPresetOption(p, p.Name))
        ];
        Sides =
        [
            new(TransverterLoSide.Low, _l.Get("Settings.Radio.Transverter.SideLow")),
            new(TransverterLoSide.High, _l.Get("Settings.Radio.Transverter.SideHigh"))
        ];
    }

    public string EnableLabel { get; }
    public IReadOnlyList<TransverterPresetOption> Presets { get; }
    public IReadOnlyList<TransverterSideOption> Sides { get; }
    public ObservableCollection<TransverterEntryViewModel> Entries { get; } = [];

    public bool IsAvailable =>
        TransverterConverter.IsSupported(RigType) && !(_singleRadioUplink && RigType == RigType.SdrConsole);

    public bool ShowSdrHint => RigSettings.IsSdrDownlinkEndpoint(RigType);

    partial void OnRigTypeChanged(RigType value)
    {
        foreach (var entry in Entries)
            entry.Refresh();
    }

    partial void OnUseConvertersChanged(bool value)
    {
        if (_loading || !value)
            return;

        if (Entries.Count == 0)
            Add();
        else if (!Entries.Any(e => e.Enabled))
            foreach (var entry in Entries)
                entry.Enabled = true;
    }

    public void Load(IEnumerable<TransverterSettings>? converters)
    {
        _loading = true;
        try
        {
            Entries.Clear();
            foreach (var converter in TransverterSettings.CloneList(converters))
                Entries.Add(new TransverterEntryViewModel(_l, this, converter));
            UseConverters = Entries.Any(e => e.Enabled);
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>First problem that stops a save, or null. Opens the entry at fault.</summary>
    public string? FindSaveError()
    {
        if (!IsAvailable || !UseConverters)
            return null;

        var entry = Entries.FirstOrDefault(e => e.Enabled && e.HasError);
        if (entry is null)
            return null;

        entry.IsExpanded = true;
        return _l.Get("Settings.Radio.Transverter.SaveError", entry.Summary, entry.Message);
    }

    public List<TransverterSettings> ToSettings() =>
        Entries.Select(e => e.ToSettings(UseConverters)).ToList();

    [RelayCommand]
    private void Add() =>
        Entries.Add(new TransverterEntryViewModel(_l, this, new TransverterSettings()) { IsExpanded = true });

    internal void Remove(TransverterEntryViewModel entry)
    {
        Entries.Remove(entry);
        if (Entries.Count == 0)
            UseConverters = false;
    }

    [RelayCommand]
    private static void OpenHelp() => Help.HelpLauncher.TryOpenHelp("radio-transverter");
}

/// <summary>One converter being edited. Frequencies are typed in MHz with Hz precision.</summary>
public sealed partial class TransverterEntryViewModel : ObservableObject
{
    private const string Prefix = "Settings.Radio.Transverter.";
    private readonly ILocalizationService _l;
    private readonly TransverterListSettingsViewModel _owner;
    private TransverterSettings _parsed;
    private bool _syncing = true;

    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private TransverterPresetOption? _selectedPreset;
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _loText = "";
    [ObservableProperty] private TransverterSideOption? _selectedSide;
    [ObservableProperty] private string _rfMinText = "";
    [ObservableProperty] private string _rfMaxText = "";
    [ObservableProperty] private string _ppmText = "";
    [ObservableProperty] private string _calHzText = "";

    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _preview = "";
    [ObservableProperty] private bool _hasPreview;
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private bool _hasMessage;

    public TransverterEntryViewModel(ILocalizationService localization, TransverterListSettingsViewModel owner, TransverterSettings source)
    {
        _l = localization;
        _owner = owner;
        _parsed = source.Clone();
        Enabled = source.Enabled;
        Name = source.Name ?? "";
        Fill(source.LoHz, source.Side, source.RfMinHz, source.RfMaxHz);
        PpmText = source.CalibrationPpm.ToString("0.######", CultureInfo.InvariantCulture);
        CalHzText = source.CalibrationHz.ToString(CultureInfo.InvariantCulture);
        _syncing = false;
        Refresh();
    }

    public IReadOnlyList<TransverterPresetOption> Presets => _owner.Presets;
    public IReadOnlyList<TransverterSideOption> Sides => _owner.Sides;

    /// <summary>True when <see cref="Message"/> blocks saving. Otherwise a message is only a warning.</summary>
    public bool HasError { get; private set; }

    public TransverterSettings ToSettings(bool listEnabled)
    {
        var copy = _parsed.Clone();
        copy.Enabled = listEnabled && Enabled;
        return copy;
    }

    [RelayCommand]
    private void Remove() => _owner.Remove(this);

    private void Fill(long lo, TransverterLoSide side, long min, long max)
    {
        LoText = Text(lo);
        RfMinText = Text(min);
        RfMaxText = Text(max);
        SelectedSide = Sides.FirstOrDefault(s => s.Value == side) ?? Sides[0];
    }

    private static string Text(long hz) => hz > 0 ? TransverterConverter.FormatMHz(hz) : "";

    partial void OnSelectedPresetChanged(TransverterPresetOption? oldValue, TransverterPresetOption? newValue)
    {
        if (_syncing || newValue?.Preset is not { } preset)
            return;

        _syncing = true;
        if (string.IsNullOrWhiteSpace(Name) || TransverterPreset.All.Any(p => p.Name == Name))
            Name = preset.Name;
        Fill(preset.LoHz, preset.Side, preset.RfMinHz, preset.RfMaxHz);
        _syncing = false;
        Refresh();
    }

    partial void OnEnabledChanged(bool value) => Refresh();
    partial void OnNameChanged(string value) => Refresh();
    partial void OnLoTextChanged(string value) => Refresh();
    partial void OnSelectedSideChanged(TransverterSideOption? value) => Refresh();
    partial void OnRfMinTextChanged(string value) => Refresh();
    partial void OnRfMaxTextChanged(string value) => Refresh();
    partial void OnPpmTextChanged(string value) => Refresh();
    partial void OnCalHzTextChanged(string value) => Refresh();

    internal void Refresh()
    {
        if (_syncing)
            return;

        var name = Name?.Trim() ?? "";
        Summary = name.Length > 0 ? name : _l.Get(Prefix + "Unnamed");

        var valid = TryMHz(LoText, out var lo);
        valid &= TryMHz(RfMinText, out var min);
        valid &= TryMHz(RfMaxText, out var max);
        valid &= TryNumber(PpmText, 0, out var ppm) && Math.Abs(ppm) <= (decimal)TransverterConverter.MaxCalibrationPpm;
        valid &= TryNumber(CalHzText, 0, out var calHz) && Math.Abs(calHz) <= 1_000_000_000m && calHz == decimal.Truncate(calHz);

        var side = SelectedSide?.Value ?? TransverterLoSide.Low;
        var candidate = new TransverterSettings
        {
            Enabled = true,
            Name = name,
            LoHz = lo,
            Side = side,
            RfMinHz = min,
            RfMaxHz = max,
            CalibrationPpm = (double)ppm,
            CalibrationHz = (long)Math.Clamp(calHz, -1_000_000_000m, 1_000_000_000m)
        };
        if (!valid)
            candidate.CalibrationPpm = 0;

        var preset = Presets.FirstOrDefault(p => p.Preset?.Matches(candidate) == true) ?? Presets[0];
        _syncing = true;
        SelectedPreset = preset;
        _syncing = false;

        Preview = "";
        HasPreview = false;
        if (!valid)
        {
            _parsed.Name = name;
            Report(_l.Get(Prefix + "InvalidNumber"), true);
            return;
        }

        _parsed = candidate;
        if (max < min)
        {
            Report(_l.Get(Prefix + "InvalidRange"), true);
            return;
        }

        if (TransverterConverter.ActualLoHz(candidate) <= 0
            || !TransverterConverter.TryRfToIf(candidate, min, out var lowIf)
            || !TransverterConverter.TryRfToIf(candidate, max, out var highIf))
        {
            Report(_l.Get(Prefix + "InvalidSide"), true);
            return;
        }

        var example = preset.Preset?.ExampleHz ?? min + (max - min) / 2;
        TransverterConverter.TryRfToIf(candidate, example, out var exampleIf);
        Preview = _l.Get(
            Prefix + "Preview",
            TransverterConverter.FormatMHz(example),
            "USB",
            TransverterConverter.FormatMHz(exampleIf),
            TransverterConverter.ToRadioMode(candidate, "USB"));
        HasPreview = true;

        var type = _owner.RigType;
        var radio = DualRadioLegSwap.Describe(type);
        if (!TransverterConverter.IsTunableByRadio(type, exampleIf))
        {
            Report(_l.Get("Rig.TransverterIfOutOfRange", TransverterConverter.FormatMHz(exampleIf), radio), true);
            return;
        }

        var badEdge = !TransverterConverter.IsTunableByRadio(type, lowIf) ? lowIf
            : !TransverterConverter.IsTunableByRadio(type, highIf) ? highIf
            : 0;
        Report(badEdge > 0
            ? _l.Get(Prefix + "EdgeWarning", TransverterConverter.FormatMHz(badEdge), radio)
            : "", false);
    }

    private void Report(string message, bool error)
    {
        HasError = error;
        Message = Enabled ? message : "";
        HasMessage = Message.Length > 0;
    }

    private static bool TryMHz(string? text, out long hz)
    {
        hz = 0;
        if (!TryNumber(text, null, out var mhz) || mhz <= 0 || mhz > TransverterConverter.MaxFrequencyHz / 1_000_000m)
            return false;

        hz = (long)Math.Round(mhz * 1_000_000m);
        return hz > 0;
    }

    /// <summary>Accepts a decimal point or comma. Grouping separators are refused.</summary>
    private static bool TryNumber(string? text, decimal? fallback, out decimal value)
    {
        var trimmed = text?.Trim() ?? "";
        if (trimmed.Length == 0)
        {
            value = fallback ?? 0;
            return fallback is not null;
        }

        return decimal.TryParse(
            trimmed.Replace(',', '.').Replace('−', '-'),
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,
            out value);
    }
}
