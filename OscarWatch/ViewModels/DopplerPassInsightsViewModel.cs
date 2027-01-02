using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OscarWatch.Core.Display;
using OscarWatch.Localization;

namespace OscarWatch.ViewModels;

public partial class DopplerPassInsightsViewModel : ViewModelBase
{
    private readonly ILocalizationService _l;
    private List<DopplerInsightCsvRow> _primaryRows = [];
    private List<DopplerInsightCsvRow> _comparisonRows = [];
    private List<DopplerInsightEventRow> _allEventRows = [];

    public DopplerPassInsightsViewModel(ILocalizationService localization)
    {
        _l = localization;
        StatusText = _l.Get("DopplerInsights.Status.Ready");
        PassSummaryText = _l.Get("DopplerInsights.PassSummary.Empty");
        ThresholdSummaryText = _l.Get("DopplerInsights.Threshold.Empty");
        ActivitySummaryText = _l.Get("DopplerInsights.Activity.Empty");
        DynamicsSummaryText = _l.Get("DopplerInsights.Dynamics.Empty");
        ComparisonSummaryText = _l.Get("DopplerInsights.Compare.Empty");
        ComparisonInterpretationTitle = _l.Get("DopplerInsights.Compare.Interpretation.EmptyTitle");
        ComparisonInterpretationText = _l.Get("DopplerInsights.Compare.Interpretation.EmptyText");
        TuningVerdictTitle = _l.Get("DopplerInsights.Verdict.EmptyTitle");
        TuningVerdictSummary = _l.Get("DopplerInsights.Verdict.EmptySummary");
        AdaptiveTitle = _l.Get("DopplerInsights.Adaptive.EmptyTitle");
        AdaptiveDetail = _l.Get("DopplerInsights.Adaptive.EmptyDetail");
        LeadTitle = _l.Get("DopplerInsights.Lead.EmptyTitle");
        LeadDetail = _l.Get("DopplerInsights.Lead.EmptyDetail");
        SettingsUsedText = _l.Get("DopplerInsights.Settings.Empty");
        PassHeadlineText = _l.Get("DopplerInsights.PassSummary.Empty");
        RefreshRecentLogs();
    }

    [ObservableProperty]
    private string _statusText = "";

    [ObservableProperty]
    private string _selectedFilePath = "";

    [ObservableProperty]
    private string _comparisonFilePath = "";

    [ObservableProperty]
    private bool _hasComparison;

    [ObservableProperty]
    private string _passSummaryText = "";

    [ObservableProperty]
    private string _thresholdSummaryText = "";

    [ObservableProperty]
    private string _activitySummaryText = "";

    [ObservableProperty]
    private string _dynamicsSummaryText = "";

    [ObservableProperty]
    private string _comparisonSummaryText = "";

    [ObservableProperty]
    private string _comparisonInterpretationTitle = "";

    [ObservableProperty]
    private string _comparisonInterpretationText = "";

    [ObservableProperty]
    private string _tuningVerdictTitle = "";

    [ObservableProperty]
    private string _tuningVerdictSummary = "";

    [ObservableProperty]
    private string _adaptiveTitle = "";

    [ObservableProperty]
    private string _adaptiveDetail = "";

    [ObservableProperty]
    private string _adaptiveAction = "";

    [ObservableProperty]
    private string _leadTitle = "";

    [ObservableProperty]
    private string _leadDetail = "";

    [ObservableProperty]
    private string _leadAction = "";

    [ObservableProperty]
    private string _settingsUsedText = "";

    [ObservableProperty]
    private string _passHeadlineText = "";

    [ObservableProperty]
    private double _maxElevationDeg;

    public ObservableCollection<string> Recommendations { get; } = [];

    public ObservableCollection<DopplerInsightEventRow> EventRows { get; } = [];

    public ObservableCollection<DopplerPassPhaseSummary> PassPhases { get; } = [];

    public ObservableCollection<DopplerInsightChartSample> PrimaryChartSamples { get; } = [];

    public ObservableCollection<DopplerInsightChartSample> ComparisonChartSamples { get; } = [];

    [ObservableProperty]
    private double _rxWritePercent;

    [ObservableProperty]
    private double _txWritePercent;

    [ObservableProperty]
    private double _belowThresholdPercent;

    [ObservableProperty]
    private double _interactivePercent;

    [ObservableProperty]
    private double _catPausedPercent;

    [ObservableProperty]
    private bool _hasData;

    [ObservableProperty]
    private string _satelliteTitle = "No pass loaded";

    [ObservableProperty]
    private string _passMetaText = "Open a Doppler CSV log or load the latest pass to begin.";

    [ObservableProperty]
    private string _comparisonFileName = "";

    [ObservableProperty]
    private string _verdictBadgeText = "Ready";

    [ObservableProperty]
    private bool _isVerdictGood;

    [ObservableProperty]
    private bool _isVerdictCaution;

    [ObservableProperty]
    private bool _isVerdictWarning;

    [ObservableProperty]
    private string _downlinkErrorP95Text = "—";

    [ObservableProperty]
    private bool _isP95Good;

    [ObservableProperty]
    private bool _isP95Warn;

    [ObservableProperty]
    private bool _isP95Bad;

    [ObservableProperty]
    private string _catWriteRateText = "—";

    [ObservableProperty]
    private string _catWriteBreakdownText = "RX — · TX —";

    [ObservableProperty]
    private string _peakSlewText = "—";

    [ObservableProperty]
    private string _maxElevationText = "—";

    [ObservableProperty]
    private string _warningsCountText = "0 warnings";

    [ObservableProperty]
    private string _peakRxDeltaText = "—";

    [ObservableProperty]
    private string _peakTxDeltaText = "—";

    [ObservableProperty]
    private string _recentLogsCountText = "0 found";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTuningView))]
    [NotifyPropertyChangedFor(nameof(IsChartView))]
    [NotifyPropertyChangedFor(nameof(IsActivityView))]
    [NotifyPropertyChangedFor(nameof(IsEventsView))]
    [NotifyPropertyChangedFor(nameof(IsCompareView))]
    private int _selectedViewIndex;

    public bool IsTuningView => SelectedViewIndex == 0;
    public bool IsChartView => SelectedViewIndex == 1;
    public bool IsActivityView => SelectedViewIndex == 2;
    public bool IsEventsView => SelectedViewIndex == 3;
    public bool IsCompareView => SelectedViewIndex == 4;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilterAll))]
    [NotifyPropertyChangedFor(nameof(IsFilterWrites))]
    [NotifyPropertyChangedFor(nameof(IsFilterManual))]
    [NotifyPropertyChangedFor(nameof(IsFilterPaused))]
    private string _eventFilterMode = "all";

    public bool IsFilterAll => string.Equals(EventFilterMode, "all", StringComparison.OrdinalIgnoreCase);
    public bool IsFilterWrites => string.Equals(EventFilterMode, "writes", StringComparison.OrdinalIgnoreCase);
    public bool IsFilterManual => string.Equals(EventFilterMode, "manual", StringComparison.OrdinalIgnoreCase);
    public bool IsFilterPaused => string.Equals(EventFilterMode, "paused", StringComparison.OrdinalIgnoreCase);

    [ObservableProperty]
    private string _eventSearchText = "";

    [ObservableProperty]
    private string _eventCountBadgeText = "0";

    [ObservableProperty]
    private string _filteredEventCountText = "0 events";

    public ObservableCollection<DopplerRecentLogItem> RecentLogs { get; } = [];
    public ObservableCollection<string> SettingsChips { get; } = [];
    public ObservableCollection<DopplerPassPhaseViewItem> PhaseCards { get; } = [];
    public ObservableCollection<DopplerInsightEventRow> FilteredEventRows { get; } = [];
    public ObservableCollection<DopplerComparisonMetricRow> ComparisonRows { get; } = [];

    partial void OnEventSearchTextChanged(string value) => RebuildFilteredEvents();

    [RelayCommand]
    private void SelectView(string? viewIndexText)
    {
        if (int.TryParse(viewIndexText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx))
            SelectedViewIndex = Math.Clamp(idx, 0, 4);
    }

    [RelayCommand]
    private void SetEventFilter(string? mode)
    {
        EventFilterMode = string.IsNullOrWhiteSpace(mode) ? "all" : mode;
        RebuildFilteredEvents();
    }

    [RelayCommand]
    private async Task SelectRecentLogAsync(DopplerRecentLogItem? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.FilePath))
            return;

        await LoadFromFileAsync(item.FilePath).ConfigureAwait(true);
    }

    public void RefreshRecentLogs()
    {
        RecentLogs.Clear();
        try
        {
            var directory = DopplerPassLogFileNameFormat.GetDefaultLogDirectory();
            if (!Directory.Exists(directory))
            {
                RecentLogsCountText = "0 found";
                return;
            }

            var files = Directory.GetFiles(directory, "*.csv", SearchOption.TopDirectoryOnly)
                .Select(path => new FileInfo(path))
                .OrderByDescending(fi => fi.LastWriteTimeUtc)
                .Take(12)
                .ToList();

            foreach (var fi in files)
            {
                var satLabel = ExtractSatelliteLabel(fi.Name);
                var timeLabel = fi.LastWriteTimeUtc.ToString("dd MMM HH:mm 'UTC'", CultureInfo.InvariantCulture);
                var sizeKb = Math.Max(1, (int)Math.Round(fi.Length / 1024.0));
                var isSelected = string.Equals(fi.FullName, SelectedFilePath, StringComparison.OrdinalIgnoreCase);
                RecentLogs.Add(new DopplerRecentLogItem(
                    fi.FullName,
                    fi.Name,
                    satLabel,
                    timeLabel,
                    $"{sizeKb} KB",
                    isSelected));
            }

            RecentLogsCountText = $"{RecentLogs.Count} found";
        }
        catch
        {
            RecentLogsCountText = "0 found";
        }
    }

    public string BuildDiagnosticReportMarkdown()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# OscarWatch Doppler Pass Insights — {SatelliteTitle}");
        sb.AppendLine();
        sb.AppendLine($"- **File:** `{Path.GetFileName(SelectedFilePath)}`");
        sb.AppendLine($"- **Pass:** {PassMetaText}");
        sb.AppendLine($"- **Verdict:** {VerdictBadgeText} — {TuningVerdictTitle}");
        sb.AppendLine($"- **Summary:** {TuningVerdictSummary}");
        sb.AppendLine();
        sb.AppendLine("## Key Metrics");
        sb.AppendLine($"- Downlink Error (p95): **{DownlinkErrorP95Text}**");
        sb.AppendLine($"- CAT Write Rate: **{CatWriteRateText}** ({CatWriteBreakdownText})");
        sb.AppendLine($"- Peak Slew: **{PeakSlewText}**");
        sb.AppendLine($"- Max Elevation: **{MaxElevationText}**");
        sb.AppendLine($"- Below Threshold: **{BelowThresholdPercent:0.1}%** · Interactive/Manual: **{InteractivePercent:0.1}%** · CAT Paused: **{CatPausedPercent:0.1}%**");
        sb.AppendLine();
        sb.AppendLine("## Recorded Settings");
        sb.AppendLine(SettingsUsedText);
        if (Recommendations.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Recommendations");
            foreach (var rec in Recommendations)
                sb.AppendLine($"- {rec}");
        }
        if (PassPhases.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Pass Phase Breakdown");
            sb.AppendLine("| Phase | RX p95 (Hz) | CAT Writes (%) | Peak Slew (Hz/s) | Max El (°) |");
            sb.AppendLine("|---|---:|---:|---:|---:|");
            foreach (var ph in PassPhases)
                sb.AppendLine($"| {ph.Label} | {ph.RxP95Hz:0} | {ph.WriteRatePct:0}% | {ph.PeakSlewHzPerSec:0} | {ph.MaxElevationDeg:0.0}° |");
        }
        return sb.ToString();
    }

    private static string ExtractSatelliteLabel(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        if (stem.StartsWith("doppler_", StringComparison.OrdinalIgnoreCase))
            stem = stem["doppler_".Length..];
        var parts = stem.Split('_', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 ? parts[0] : stem;
    }

    [RelayCommand]
    private async Task LoadLatestAsync()
    {
        try
        {
            var directory = DopplerPassLogFileNameFormat.GetDefaultLogDirectory();
            if (!Directory.Exists(directory))
            {
                StatusText = _l.Get("DopplerInsights.Status.NoLogsFolder", directory);
                return;
            }

            DopplerPassLogFileNameFormat.PruneOlderThanRetention(directory);

            var latest = Directory.GetFiles(directory, "*.csv", SearchOption.TopDirectoryOnly)
                .Select(path => new FileInfo(path))
                .OrderByDescending(fi => fi.LastWriteTimeUtc)
                .FirstOrDefault();

            if (latest is null)
            {
                StatusText = _l.Get("DopplerInsights.Status.NoCsvLogs", directory);
                return;
            }

            await LoadFromFileAsync(latest.FullName).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            StatusText = _l.Get("DopplerInsights.Status.LoadFailed", ex.Message);
        }
    }

    [RelayCommand]
    private void OpenLogFolder()
    {
        try
        {
            DopplerPassLogFileNameFormat.OpenLogDirectory(null);
            StatusText = _l.Get("DopplerInsights.Status.OpenFolderOk");
        }
        catch (Exception ex)
        {
            StatusText = _l.Get("DopplerInsights.Status.OpenFolderFailed", ex.Message);
        }
    }

    [RelayCommand]
    private void ClearComparison()
    {
        _comparisonRows = [];
        ComparisonChartSamples.Clear();
        ComparisonRows.Clear();
        ComparisonFilePath = "";
        ComparisonFileName = "";
        HasComparison = false;
        ComparisonSummaryText = _l.Get("DopplerInsights.Compare.Empty");
        ComparisonInterpretationTitle = _l.Get("DopplerInsights.Compare.Interpretation.EmptyTitle");
        ComparisonInterpretationText = _l.Get("DopplerInsights.Compare.Interpretation.EmptyText");
    }

    public async Task LoadFromFileAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            StatusText = _l.Get("DopplerInsights.Status.FileMissing");
            return;
        }

        SelectedFilePath = path;
        StatusText = _l.Get("DopplerInsights.Status.Loading");

        try
        {
            var lines = await File.ReadAllLinesAsync(path).ConfigureAwait(true);
            _primaryRows = ParseRows(lines, out _passSettings);
            ApplyPrimaryMetrics(_primaryRows);
            RebuildChartSamples();
            UpdateComparisonSummary();
            RefreshRecentLogs();
            StatusText = _l.Get("DopplerInsights.Status.Loaded", _primaryRows.Count);
        }
        catch (Exception ex)
        {
            StatusText = _l.Get("DopplerInsights.Status.LoadFailed", ex.Message);
        }
    }

    public async Task LoadComparisonFromFileAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            StatusText = _l.Get("DopplerInsights.Status.FileMissing");
            return;
        }

        ComparisonFilePath = path;
        ComparisonFileName = Path.GetFileName(path);
        StatusText = _l.Get("DopplerInsights.Status.LoadingCompare");

        try
        {
            var lines = await File.ReadAllLinesAsync(path).ConfigureAwait(true);
            _comparisonRows = ParseRows(lines, out _);
            HasComparison = _comparisonRows.Count > 0;
            RebuildChartSamples();
            UpdateComparisonSummary();
            StatusText = _l.Get("DopplerInsights.Status.LoadedCompare", _comparisonRows.Count);
        }
        catch (Exception ex)
        {
            StatusText = _l.Get("DopplerInsights.Status.LoadFailed", ex.Message);
        }
    }

    private DopplerPassSettingsSnapshot? _passSettings;

    private void ApplyPrimaryMetrics(List<DopplerInsightCsvRow> rows)
    {
        Recommendations.Clear();
        EventRows.Clear();
        FilteredEventRows.Clear();
        _allEventRows.Clear();
        PassPhases.Clear();
        PhaseCards.Clear();
        SettingsChips.Clear();

        if (rows.Count == 0)
        {
            HasData = false;
            SatelliteTitle = "No pass loaded";
            PassMetaText = "Open a Doppler CSV log or load the latest pass to begin.";
            VerdictBadgeText = "Ready";
            IsVerdictGood = false;
            IsVerdictCaution = false;
            IsVerdictWarning = false;
            DownlinkErrorP95Text = "—";
            IsP95Good = false;
            IsP95Warn = false;
            IsP95Bad = false;
            CatWriteRateText = "—";
            CatWriteBreakdownText = "RX — · TX —";
            PeakSlewText = "—";
            MaxElevationText = "—";
            WarningsCountText = "0 warnings";
            PeakRxDeltaText = "—";
            PeakTxDeltaText = "—";
            CatPausedPercent = 0;
            EventCountBadgeText = "0";
            FilteredEventCountText = "0 events";
            PassSummaryText = _l.Get("DopplerInsights.PassSummary.Empty");
            ThresholdSummaryText = _l.Get("DopplerInsights.Threshold.Empty");
            ActivitySummaryText = _l.Get("DopplerInsights.Activity.Empty");
            DynamicsSummaryText = _l.Get("DopplerInsights.Dynamics.Empty");
            PassHeadlineText = _l.Get("DopplerInsights.PassSummary.Empty");
            RxWritePercent = 0;
            TxWritePercent = 0;
            BelowThresholdPercent = 0;
            InteractivePercent = 0;
            MaxElevationDeg = 0;
            TuningVerdictTitle = _l.Get("DopplerInsights.Verdict.EmptyTitle");
            TuningVerdictSummary = _l.Get("DopplerInsights.Verdict.EmptySummary");
            AdaptiveTitle = _l.Get("DopplerInsights.Adaptive.EmptyTitle");
            AdaptiveDetail = _l.Get("DopplerInsights.Adaptive.EmptyDetail");
            AdaptiveAction = "";
            LeadTitle = _l.Get("DopplerInsights.Lead.EmptyTitle");
            LeadDetail = _l.Get("DopplerInsights.Lead.EmptyDetail");
            LeadAction = "";
            SettingsUsedText = _l.Get("DopplerInsights.Settings.Empty");
            Recommendations.Add(_l.Get("DopplerInsights.Reco.Empty"));
            return;
        }

        HasData = true;
        var snapshots = rows.Where(r => string.Equals(r.Event, "snapshot", StringComparison.OrdinalIgnoreCase)).ToList();
        var writeRows = rows.Where(r => string.Equals(r.Event, "cat_write", StringComparison.OrdinalIgnoreCase)).ToList();
        var offsetRows = rows.Where(r => string.Equals(r.Event, "offset_change", StringComparison.OrdinalIgnoreCase)).ToList();

        var total = rows.Count;
        var rxWrites = rows.Count(r => r.WroteRx);
        var txWrites = rows.Count(r => r.WroteTx);
        var belowThresholdCount = rows.Count(r => r.BelowThreshold);
        var interactiveCount = rows.Count(r => r.Interactive);
        var catPausedCount = rows.Count(r => r.CatPaused);

        var effectiveThresholdAvg = AverageOrZero(rows.Select(r => (double)r.EffectiveThresholdHz));
        var baseThresholdAvg = AverageOrZero(rows.Select(r => (double)r.BaseThresholdHz));
        var thresholdReductionPct = baseThresholdAvg <= 0
            ? 0
            : Math.Max(0, (baseThresholdAvg - effectiveThresholdAvg) / baseThresholdAvg * 100.0);

        var rxAbs = rows.Select(r => Math.Abs((double)r.RxDeltaHz)).ToList();
        var txAbs = rows.Select(r => Math.Abs((double)r.TxDeltaHz)).ToList();
        var rxP95 = P95(rxAbs);
        var maxRxDelta = rxAbs.DefaultIfEmpty(0).Max();
        var maxTxDelta = txAbs.DefaultIfEmpty(0).Max();
        var maxSlew = rows.Select(r => Math.Abs(r.SlewHzPerSec)).DefaultIfEmpty(0).Max();
        var leadEnabledPct = Percent(rows.Count(r => r.LeadEnabled), total);

        RxWritePercent = Percent(rxWrites, total);
        TxWritePercent = Percent(txWrites, total);
        BelowThresholdPercent = Percent(belowThresholdCount, total);
        InteractivePercent = Percent(interactiveCount, total);
        CatPausedPercent = Percent(catPausedCount, total);

        var start = rows.Min(r => r.Utc);
        var end = rows.Max(r => r.Utc);
        var durationMin = Math.Max(0, (end - start).TotalMinutes);
        var sat = rows.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.SatelliteName))?.SatelliteName ?? "-";
        SatelliteTitle = sat;
        PassMetaText = $"{start.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} – {end.ToString("HH:mm", CultureInfo.InvariantCulture)} UTC · {durationMin.ToString("0.0", CultureInfo.InvariantCulture)} min · {total} rows";

        DownlinkErrorP95Text = $"{rxP95:N0} Hz";
        IsP95Good = rxP95 <= 35;
        IsP95Warn = rxP95 > 35 && rxP95 <= 120;
        IsP95Bad = rxP95 > 120;

        CatWriteRateText = $"{RxWritePercent.ToString("0.0", CultureInfo.InvariantCulture)}%";
        CatWriteBreakdownText = $"RX {RxWritePercent.ToString("0.0", CultureInfo.InvariantCulture)}% · TX {TxWritePercent.ToString("0.0", CultureInfo.InvariantCulture)}%";
        PeakSlewText = $"{maxSlew.ToString("0", CultureInfo.InvariantCulture)} Hz/s";
        PeakRxDeltaText = $"{maxRxDelta:N0} Hz";
        PeakTxDeltaText = $"{maxTxDelta:N0} Hz";

        var warningFlags = 0;
        if (catPausedCount > 0) warningFlags++;
        if (interactiveCount > 0) warningFlags++;
        if (rxP95 > 120) warningFlags++;
        WarningsCountText = warningFlags == 0 ? "0 warnings" : $"{warningFlags} warning(s) flagged";

        if (catPausedCount > 0 || rxP95 > 120 || (RxWritePercent < 0.5 && rxP95 > 60))
        {
            VerdictBadgeText = "Attention needed";
            IsVerdictWarning = true;
            IsVerdictCaution = false;
            IsVerdictGood = false;
        }
        else if (rxP95 > 35 || interactiveCount > 0)
        {
            VerdictBadgeText = "Review tuning";
            IsVerdictWarning = false;
            IsVerdictCaution = true;
            IsVerdictGood = false;
        }
        else
        {
            VerdictBadgeText = "Good tracking";
            IsVerdictWarning = false;
            IsVerdictCaution = false;
            IsVerdictGood = true;
        }
        PassSummaryText = _l.Get(
            "DopplerInsights.PassSummary.Value",
            sat,
            start.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            end.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            Math.Max(0, (end - start).TotalMinutes).ToString("0.0", CultureInfo.InvariantCulture),
            total,
            snapshots.Count,
            writeRows.Count,
            offsetRows.Count);

        ThresholdSummaryText = _l.Get(
            "DopplerInsights.Threshold.Value",
            baseThresholdAvg.ToString("0", CultureInfo.InvariantCulture),
            effectiveThresholdAvg.ToString("0", CultureInfo.InvariantCulture),
            thresholdReductionPct.ToString("0", CultureInfo.InvariantCulture),
            BelowThresholdPercent.ToString("0.0", CultureInfo.InvariantCulture));

        ActivitySummaryText = _l.Get(
            "DopplerInsights.Activity.Value",
            RxWritePercent.ToString("0.0", CultureInfo.InvariantCulture),
            TxWritePercent.ToString("0.0", CultureInfo.InvariantCulture),
            InteractivePercent.ToString("0.0", CultureInfo.InvariantCulture),
            catPausedCount,
            leadEnabledPct.ToString("0.0", CultureInfo.InvariantCulture));

        DynamicsSummaryText = _l.Get(
            "DopplerInsights.Dynamics.Value",
            AverageOrZero(rxAbs).ToString("0", CultureInfo.InvariantCulture),
            P95(rxAbs).ToString("0", CultureInfo.InvariantCulture),
            AverageOrZero(txAbs).ToString("0", CultureInfo.InvariantCulture),
            P95(txAbs).ToString("0", CultureInfo.InvariantCulture),
            maxSlew.ToString("0", CultureInfo.InvariantCulture));

        MaxElevationDeg = rows.Max(r => r.ElevationDeg);
        MaxElevationText = $"{MaxElevationDeg.ToString("0.0", CultureInfo.InvariantCulture)}°";
        PassHeadlineText = _l.Get(
            "DopplerInsights.PassHeadline.Value",
            sat,
            Math.Max(0, (end - start).TotalMinutes).ToString("0.0", CultureInfo.InvariantCulture),
            MaxElevationDeg.ToString("0.0", CultureInfo.InvariantCulture));

        var assessment = DopplerPassInsightsAnalyzer.Assess(_l, rows, _passSettings);
        TuningVerdictTitle = assessment.VerdictTitle;
        TuningVerdictSummary = assessment.VerdictSummary;
        AdaptiveTitle = assessment.AdaptiveTitle;
        AdaptiveDetail = assessment.AdaptiveDetail;
        AdaptiveAction = assessment.AdaptiveAction;
        LeadTitle = assessment.LeadTitle;
        LeadDetail = assessment.LeadDetail;
        LeadAction = assessment.LeadAction;
        SettingsUsedText = assessment.SettingsUsedText;
        foreach (var chip in assessment.SettingsUsedText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            SettingsChips.Add(chip.TrimEnd('.'));

        Recommendations.Clear();
        foreach (var recommendation in assessment.Recommendations)
            Recommendations.Add(recommendation);

        var builtPhases = DopplerPassInsightsAnalyzer.BuildPassPhases(_l, rows);
        var maxPhaseP95 = builtPhases.Select(p => p.RxP95Hz).DefaultIfEmpty(50).Max();
        if (maxPhaseP95 < 50)
            maxPhaseP95 = 50;

        foreach (var phase in builtPhases)
        {
            PassPhases.Add(phase);
            var pct = Math.Clamp(phase.RxP95Hz / maxPhaseP95 * 100.0, 4.0, 100.0);
            PhaseCards.Add(new DopplerPassPhaseViewItem(
                phase.Label,
                $"p95 {phase.RxP95Hz:N0} Hz",
                $"CAT writes {phase.WriteRatePct:0}% · Slew {phase.PeakSlewHzPerSec:0} Hz/s · Max El {phase.MaxElevationDeg:0.0}°",
                pct,
                phase.RxP95Hz <= 35,
                phase.RxP95Hz > 35 && phase.RxP95Hz <= 120,
                phase.RxP95Hz > 120));
        }

        foreach (var row in rows.OrderByDescending(r => r.Utc).Take(400))
        {
            var eventRow = new DopplerInsightEventRow(
                row.Utc.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                row.Event,
                row.RxDeltaHz,
                row.TxDeltaHz,
                row.WroteRx,
                row.WroteTx,
                row.BelowThreshold,
                row.Notes ?? "",
                row.CatPaused,
                row.Interactive);
            _allEventRows.Add(eventRow);
            if (EventRows.Count < 160)
                EventRows.Add(eventRow);
        }

        EventCountBadgeText = _allEventRows.Count.ToString(CultureInfo.InvariantCulture);
        RebuildFilteredEvents();
    }

    private void RebuildFilteredEvents()
    {
        FilteredEventRows.Clear();
        var query = EventSearchText?.Trim() ?? "";

        foreach (var ev in _allEventRows)
        {
            if (IsFilterWrites && !(ev.WroteRx || ev.WroteTx))
                continue;
            if (IsFilterManual && !ev.Interactive && !string.Equals(ev.Event, "offset_change", StringComparison.OrdinalIgnoreCase))
                continue;
            if (IsFilterPaused && !ev.CatPaused)
                continue;

            if (!string.IsNullOrEmpty(query))
            {
                var matches = ev.Utc.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || ev.Event.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || ev.Notes.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || ev.RxDeltaHz.ToString(CultureInfo.InvariantCulture).Contains(query, StringComparison.OrdinalIgnoreCase)
                    || ev.TxDeltaHz.ToString(CultureInfo.InvariantCulture).Contains(query, StringComparison.OrdinalIgnoreCase);
                if (!matches)
                    continue;
            }

            FilteredEventRows.Add(ev);
        }

        FilteredEventCountText = $"{FilteredEventRows.Count} of {_allEventRows.Count} events";
    }

    private void RebuildChartSamples()
    {
        PrimaryChartSamples.Clear();
        foreach (var sample in BuildChartSamples(_primaryRows))
            PrimaryChartSamples.Add(sample);

        ComparisonChartSamples.Clear();
        foreach (var sample in BuildChartSamples(_comparisonRows))
            ComparisonChartSamples.Add(sample);
    }

    private void UpdateComparisonSummary()
    {
        ComparisonRows.Clear();
        if (_primaryRows.Count == 0 || _comparisonRows.Count == 0)
        {
            ComparisonSummaryText = _l.Get("DopplerInsights.Compare.Empty");
            ComparisonInterpretationTitle = _l.Get("DopplerInsights.Compare.Interpretation.EmptyTitle");
            ComparisonInterpretationText = _l.Get("DopplerInsights.Compare.Interpretation.EmptyText");
            HasComparison = _comparisonRows.Count > 0;
            return;
        }

        var primary = Summarize(_primaryRows);
        var compare = Summarize(_comparisonRows);
        ComparisonSummaryText = _l.Get(
            "DopplerInsights.Compare.Value",
            Path.GetFileName(SelectedFilePath),
            primary.RxWritePct.ToString("0.0", CultureInfo.InvariantCulture),
            primary.TxWritePct.ToString("0.0", CultureInfo.InvariantCulture),
            primary.RxP95.ToString("0", CultureInfo.InvariantCulture),
            primary.TxP95.ToString("0", CultureInfo.InvariantCulture),
            Path.GetFileName(ComparisonFilePath),
            compare.RxWritePct.ToString("0.0", CultureInfo.InvariantCulture),
            compare.TxWritePct.ToString("0.0", CultureInfo.InvariantCulture),
            compare.RxP95.ToString("0", CultureInfo.InvariantCulture),
            compare.TxP95.ToString("0", CultureInfo.InvariantCulture));

        var rxWriteDelta = compare.RxWritePct - primary.RxWritePct;
        var txWriteDelta = compare.TxWritePct - primary.TxWritePct;
        var rxP95Delta = compare.RxP95 - primary.RxP95;
        var txP95Delta = compare.TxP95 - primary.TxP95;

        ComparisonRows.Add(new DopplerComparisonMetricRow(
            "Downlink Error (p95)",
            $"{primary.RxP95:N0} Hz",
            $"{compare.RxP95:N0} Hz",
            $"{Signed(rxP95Delta)} Hz",
            rxP95Delta < -5,
            rxP95Delta > 5));
        ComparisonRows.Add(new DopplerComparisonMetricRow(
            "Uplink Error (p95)",
            $"{primary.TxP95:N0} Hz",
            $"{compare.TxP95:N0} Hz",
            $"{Signed(txP95Delta)} Hz",
            txP95Delta < -5,
            txP95Delta > 5));
        ComparisonRows.Add(new DopplerComparisonMetricRow(
            "RX CAT Write Rate",
            $"{primary.RxWritePct:0.0}%",
            $"{compare.RxWritePct:0.0}%",
            $"{Signed(rxWriteDelta)}%",
            false,
            false));
        ComparisonRows.Add(new DopplerComparisonMetricRow(
            "TX CAT Write Rate",
            $"{primary.TxWritePct:0.0}%",
            $"{compare.TxWritePct:0.0}%",
            $"{Signed(txWriteDelta)}%",
            false,
            false));

        var score = 0;
        if (rxP95Delta < -8)
            score++;
        if (txP95Delta < -8)
            score++;
        if (Math.Abs(rxWriteDelta) <= 8)
            score++;
        if (Math.Abs(txWriteDelta) <= 8)
            score++;

        ComparisonInterpretationTitle = score switch
        {
            >= 3 => _l.Get("DopplerInsights.Compare.Interpretation.BetterTitle"),
            <= 1 => _l.Get("DopplerInsights.Compare.Interpretation.WorseTitle"),
            _ => _l.Get("DopplerInsights.Compare.Interpretation.MixedTitle")
        };

        var action = ResolveComparisonAction(rxWriteDelta, txWriteDelta, rxP95Delta, txP95Delta);
        ComparisonInterpretationText = _l.Get(
            "DopplerInsights.Compare.Interpretation.Value",
            Signed(rxWriteDelta),
            Signed(txWriteDelta),
            Signed(rxP95Delta),
            Signed(txP95Delta),
            action);
    }

    private string ResolveComparisonAction(double rxWriteDelta, double txWriteDelta, double rxP95Delta, double txP95Delta)
    {
        if (rxP95Delta > 10 || txP95Delta > 10)
            return _l.Get("DopplerInsights.Compare.Action.IncreaseAggression");

        if (Math.Abs(rxWriteDelta) > 12 || Math.Abs(txWriteDelta) > 12)
            return _l.Get("DopplerInsights.Compare.Action.StabilizeWrites");

        if (rxP95Delta < -10 && txP95Delta < -10)
            return _l.Get("DopplerInsights.Compare.Action.KeepSettings");

        return _l.Get("DopplerInsights.Compare.Action.SmallStep");
    }

    private static string Signed(double value)
    {
        var prefix = value >= 0 ? "+" : "";
        return prefix + value.ToString("0.0", CultureInfo.InvariantCulture);
    }

    private static DopplerAggregateSummary Summarize(IReadOnlyList<DopplerInsightCsvRow> rows)
    {
        if (rows.Count == 0)
            return new DopplerAggregateSummary(0, 0, 0, 0);

        var total = rows.Count;
        var rxWritePct = Percent(rows.Count(r => r.WroteRx), total);
        var txWritePct = Percent(rows.Count(r => r.WroteTx), total);
        var rxP95 = P95(rows.Select(r => Math.Abs((double)r.RxDeltaHz)));
        var txP95 = P95(rows.Select(r => Math.Abs((double)r.TxDeltaHz)));
        return new DopplerAggregateSummary(rxWritePct, txWritePct, rxP95, txP95);
    }

    private static IReadOnlyList<DopplerInsightChartSample> BuildChartSamples(IReadOnlyList<DopplerInsightCsvRow> rows)
    {
        if (rows.Count == 0)
            return [];

        var sorted = rows
            .Where(r => r.Utc > DateTime.MinValue)
            .OrderBy(r => r.Utc)
            .ToList();
        if (sorted.Count == 0)
            return [];

        var startUtc = sorted[0].Utc;
        return sorted.Select(r => new DopplerInsightChartSample(
            SecondsFromStart: Math.Max(0, (r.Utc - startUtc).TotalSeconds),
            AbsRxDeltaHz: Math.Abs(r.RxDeltaHz),
            AbsTxDeltaHz: Math.Abs(r.TxDeltaHz),
            BaseThresholdHz: Math.Max(0, r.BaseThresholdHz),
            EffectiveThresholdHz: Math.Max(0, r.EffectiveThresholdHz),
            ElevationDeg: r.ElevationDeg,
            SlewHzPerSec: Math.Abs(r.SlewHzPerSec),
            WroteRx: r.WroteRx,
            WroteTx: r.WroteTx,
            BelowThreshold: r.BelowThreshold))
            .ToArray();
    }

    private static List<DopplerInsightCsvRow> ParseRows(IReadOnlyList<string> lines, out DopplerPassSettingsSnapshot? settings)
    {
        settings = null;
        var rows = new List<DopplerInsightCsvRow>();
        string[]? header = null;
        Dictionary<string, int>? index = null;

        foreach (var raw in lines)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            if (raw.StartsWith('#'))
            {
                if (settings is null)
                    settings = DopplerPassInsightsAnalyzer.ParseSettingsComment(raw);
                continue;
            }

            var columns = ParseCsvLine(raw);
            if (header is null)
            {
                header = columns.ToArray();
                index = BuildHeaderIndex(header);
                continue;
            }

            if (index is null)
                continue;

            rows.Add(new DopplerInsightCsvRow(
                Utc: ReadDate(columns, index, "Utc"),
                Event: ReadString(columns, index, "Event"),
                SatelliteName: ReadString(columns, index, "Satellite"),
                ElevationDeg: ReadDouble(columns, index, "ElevDeg"),
                BaseThresholdHz: ReadInt(columns, index, "BaseThresholdHz"),
                EffectiveThresholdHz: ReadInt(columns, index, "EffectiveThresholdHz"),
                SlewHzPerSec: ReadDouble(columns, index, "SlewHzPerSec"),
                RxDeltaHz: ReadLong(columns, index, "RxDeltaHz"),
                TxDeltaHz: ReadLong(columns, index, "TxDeltaHz"),
                WroteRx: ReadBool(columns, index, "WroteRx"),
                WroteTx: ReadBool(columns, index, "WroteTx"),
                BelowThreshold: ReadBool(columns, index, "BelowThreshold"),
                Interactive: ReadBool(columns, index, "Interactive"),
                CatPaused: ReadBool(columns, index, "CatPaused"),
                LeadEnabled: ReadBool(columns, index, "LeadEnabled"),
                Notes: ReadString(columns, index, "Notes")));
        }

        return rows;
    }

    private static Dictionary<string, int> BuildHeaderIndex(IReadOnlyList<string> header)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < header.Count; i++)
            map[header[i]] = i;
        return map;
    }

    private static List<string> ParseCsvLine(string line)
    {
        var result = new List<string>();
        var current = new System.Text.StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                    continue;
                }

                inQuotes = !inQuotes;
                continue;
            }

            if (ch == ',' && !inQuotes)
            {
                result.Add(current.ToString());
                current.Clear();
                continue;
            }

            current.Append(ch);
        }

        result.Add(current.ToString());
        return result;
    }

    private static string ReadString(IReadOnlyList<string> columns, IReadOnlyDictionary<string, int> index, string key)
    {
        if (!index.TryGetValue(key, out var i) || i < 0 || i >= columns.Count)
            return "";
        return columns[i].Trim();
    }

    private static int ReadInt(IReadOnlyList<string> columns, IReadOnlyDictionary<string, int> index, string key)
    {
        var text = ReadString(columns, index, key);
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : 0;
    }

    private static long ReadLong(IReadOnlyList<string> columns, IReadOnlyDictionary<string, int> index, string key)
    {
        var text = ReadString(columns, index, key);
        return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : 0;
    }

    private static double ReadDouble(IReadOnlyList<string> columns, IReadOnlyDictionary<string, int> index, string key)
    {
        var text = ReadString(columns, index, key);
        return double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var value)
            ? value
            : 0;
    }

    private static bool ReadBool(IReadOnlyList<string> columns, IReadOnlyDictionary<string, int> index, string key)
    {
        var text = ReadString(columns, index, key);
        if (string.Equals(text, "1", StringComparison.Ordinal) || string.Equals(text, "true", StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(text, "0", StringComparison.Ordinal) || string.Equals(text, "false", StringComparison.OrdinalIgnoreCase))
            return false;
        return false;
    }

    private static DateTime ReadDate(IReadOnlyList<string> columns, IReadOnlyDictionary<string, int> index, string key)
    {
        var text = ReadString(columns, index, key);
        if (DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var precise))
            return precise;

        if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var fallback))
            return fallback;

        return DateTime.MinValue;
    }

    private static double Percent(int count, int total) => total <= 0 ? 0 : count * 100.0 / total;

    private static double AverageOrZero(IEnumerable<double> values)
    {
        var list = values as IReadOnlyList<double> ?? values.ToList();
        return list.Count == 0 ? 0 : list.Average();
    }

    private static double P95(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        if (sorted.Length == 0)
            return 0;

        var index = (int)Math.Ceiling(sorted.Length * 0.95) - 1;
        index = Math.Clamp(index, 0, sorted.Length - 1);
        return sorted[index];
    }
}

public sealed record DopplerInsightEventRow(
    string Utc,
    string Event,
    long RxDeltaHz,
    long TxDeltaHz,
    bool WroteRx,
    bool WroteTx,
    bool BelowThreshold,
    string Notes,
    bool CatPaused = false,
    bool Interactive = false)
{
    public string RxDeltaLabel => RxDeltaHz >= 0 ? $"+{RxDeltaHz:N0} Hz" : $"{RxDeltaHz:N0} Hz";
    public string TxDeltaLabel => TxDeltaHz >= 0 ? $"+{TxDeltaHz:N0} Hz" : $"{TxDeltaHz:N0} Hz";
}

public sealed record DopplerRecentLogItem(
    string FilePath,
    string FileName,
    string SatelliteName,
    string TimeLabel,
    string SizeLabel,
    bool IsSelected);

public sealed record DopplerPassPhaseViewItem(
    string Label,
    string P95Label,
    string MetricsLabel,
    double BarPercent,
    bool IsGood,
    bool IsWarn,
    bool IsBad);

public sealed record DopplerComparisonMetricRow(
    string Metric,
    string PrimaryValue,
    string ComparisonValue,
    string DeltaText,
    bool IsImproved,
    bool IsDegraded);

public sealed record DopplerInsightChartSample(
    double SecondsFromStart,
    long AbsRxDeltaHz,
    long AbsTxDeltaHz,
    int BaseThresholdHz,
    int EffectiveThresholdHz,
    double ElevationDeg,
    double SlewHzPerSec,
    bool WroteRx,
    bool WroteTx,
    bool BelowThreshold);

internal sealed record DopplerInsightCsvRow(
    DateTime Utc,
    string Event,
    string SatelliteName,
    double ElevationDeg,
    int BaseThresholdHz,
    int EffectiveThresholdHz,
    double SlewHzPerSec,
    long RxDeltaHz,
    long TxDeltaHz,
    bool WroteRx,
    bool WroteTx,
    bool BelowThreshold,
    bool Interactive,
    bool CatPaused,
    bool LeadEnabled,
    string Notes);

internal sealed record DopplerAggregateSummary(
    double RxWritePct,
    double TxWritePct,
    double RxP95,
    double TxP95);
