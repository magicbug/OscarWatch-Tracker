using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OscarWatch.Core.Sstv;
using OscarWatch.Localization;
using OscarWatch.Sstv;
using Serilog;

namespace OscarWatch.ViewModels;

public enum SstvCompareMode
{
    Split,
    Processed,
    Original,
}

/// <summary>
/// ViewModel for the extensible SSTV Post-Processing studio window.
/// Runs <see cref="SstvPostProcessPipeline"/> asynchronously with cancellation on a cloned
/// copy and always saves results as a new PNG copy so the original is never modified.
/// </summary>
public partial class SstvPostProcessViewModel : ViewModelBase, IDisposable
{
    private static readonly ILogger Log = Serilog.Log.ForContext<SstvPostProcessViewModel>();

    private readonly ILocalizationService _l;
    private readonly SstvImage _original;
    private readonly IReadOnlyList<SstvLineQuality>? _lineQuality;
    private readonly string? _sourcePath;
    private readonly string _fallbackDirectory;
    private readonly DateTime _receivedUtc;
    private readonly SstvMode? _mode;
    private readonly string? _satellite;
    private readonly DispatcherTimer _debounceTimer;

    private CancellationTokenSource? _runCts;
    private SstvImage _processed;
    private SstvProtectionMask _mask;
    private WriteableBitmap? _previewA;
    private WriteableBitmap? _previewB;
    private bool _useA;
    private bool _suppressSchedule;
    private bool _disposed;

    public SstvPostProcessViewModel(
        ILocalizationService localization,
        SstvImage source,
        string? sourcePath,
        string fallbackDirectory,
        DateTime receivedUtc,
        SstvMode? mode,
        string? satellite,
        IReadOnlyList<SstvLineQuality>? lineQuality = null)
    {
        _l = localization;
        _original = source.Clone();
        _processed = source.Clone();
        _lineQuality = lineQuality;
        _sourcePath = sourcePath;
        _fallbackDirectory = fallbackDirectory;
        _receivedUtc = receivedUtc;
        _mode = mode;
        _satellite = satellite;

        _mask = SstvProtectionMask.Empty(_original.Height);
        MaxBandRows = Math.Min(SstvBandProtectionOptions.MaxManualBandRows, Math.Max(0, _original.Height / 2));
        MaxSideMarginPx = Math.Min(SstvBandProtectionOptions.MaxManualSideMarginPx, Math.Max(0, _original.Width / 3));
        MaxPhaseShiftPx = Math.Min(SstvSlantPhaseOptions.MaxPhasePixels, Math.Max(16, _original.Width / 2));
        MaxCropVerticalPx = Math.Max(0, (_original.Height - SstvCropOptions.MinOutputSize) / 2);
        MaxCropHorizontalPx = Math.Max(0, (_original.Width - SstvCropOptions.MinOutputSize) / 2);

        WindowSubtitle = sourcePath is not null
            ? Path.GetFileName(sourcePath)
            : mode?.Name ?? "";
        _statusText = _l.Get("Sstv.PostProcess.Ready");
        _protectedSummaryText = "";

        _debounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        _debounceTimer.Tick += (_, _) =>
        {
            _debounceTimer.Stop();
            _ = RunPipelineAsync();
        };

        RedrawComposite();
        _ = RunPipelineAsync();
    }

    public string WindowSubtitle { get; }
    public int MaxBandRows { get; }
    public int MaxSideMarginPx { get; }
    public int MinPhaseShiftPx => -MaxPhaseShiftPx;
    public int MaxPhaseShiftPx { get; }
    public int MaxCropVerticalPx { get; }
    public int MaxCropHorizontalPx { get; }

    public string DimensionsText
    {
        get
        {
            var baseText = $"{_original.Width} × {_original.Height}";
            var crop = BuildCropOptions();
            if (crop.HasEffect)
            {
                var (_, _, cw, ch) = SstvPostProcessStages.GetCropBounds(_original.Width, _original.Height, crop);
                baseText += $" → {cw} × {ch}";
            }
            return _mode is not null ? $"{baseText}  ·  {_mode.Name}" : baseText;
        }
    }

    /// <summary>Populated when the operator saves a copy.</summary>
    public string? SavedCopyPath { get; private set; }

    /// <summary>Populated with the saved image when the operator saves a copy.</summary>
    public SstvImage? SavedImage { get; private set; }

    /// <summary>Raised when the dialog should close after saving a copy.</summary>
    public event EventHandler? SavedAndReadyToClose;

    [ObservableProperty]
    private Bitmap? _previewBitmap;

    [ObservableProperty]
    private bool _isProcessing;

    [ObservableProperty]
    private string _statusText;

    [ObservableProperty]
    private string _protectedSummaryText;

    [ObservableProperty]
    private string _errorText = "";

    // --- Comparison controls ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSplitMode), nameof(IsProcessedMode), nameof(IsOriginalMode), nameof(ShowSplitHandle), nameof(ShowOriginalBadge), nameof(ShowProcessedBadge))]
    private SstvCompareMode _compareMode = SstvCompareMode.Split;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSplitHandle), nameof(ShowOriginalBadge), nameof(ShowProcessedBadge))]
    private bool _isHoldingOriginal;

    [ObservableProperty]
    private double _splitRatio = 0.5;

    [ObservableProperty]
    private bool _showProtectedOverlay;

    public bool IsSplitMode => CompareMode == SstvCompareMode.Split;
    public bool IsProcessedMode => CompareMode == SstvCompareMode.Processed;
    public bool IsOriginalMode => CompareMode == SstvCompareMode.Original;
    public bool ShowSplitHandle => !IsHoldingOriginal && CompareMode == SstvCompareMode.Split;
    public bool ShowOriginalBadge => IsHoldingOriginal || CompareMode == SstvCompareMode.Split;
    public bool ShowProcessedBadge => !IsHoldingOriginal && CompareMode == SstvCompareMode.Split;

    // --- Stage 1: Denoise (NLM) ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDenoiseControlsEnabled))]
    private bool _denoiseEnabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StrengthReadout), nameof(IsPresetLight), nameof(IsPresetDefault), nameof(IsPresetStrong))]
    private double _strength = SstvDenoiseOptions.DefaultStrength;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPatch3), nameof(IsPatch5), nameof(IsPatch7))]
    private int _patchSize = SstvDenoiseOptions.DefaultPatchSize;

    [ObservableProperty]
    private bool _preserveCleanAreas = true;

    public bool IsDenoiseControlsEnabled => DenoiseEnabled;
    public string StrengthReadout => $"{Math.Round(Strength):0}";
    public bool IsPresetLight => Math.Abs(Strength - 15) < 0.5;
    public bool IsPresetDefault => Math.Abs(Strength - SstvDenoiseOptions.DefaultStrength) < 0.5;
    public bool IsPresetStrong => Math.Abs(Strength - 60) < 0.5;
    public bool IsPatch3 => PatchSize == 3;
    public bool IsPatch5 => PatchSize == 5;
    public bool IsPatch7 => PatchSize == 7;

    // --- Stage 2: Noise-only band & margin protection ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAutoSensitivityEnabled))]
    private bool _protectNoiseBands = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAutoSensitivityEnabled))]
    private bool _autoDetectBands = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoSensitivityReadout))]
    private double _autoSensitivity = SstvBandProtectionOptions.DefaultAutoSensitivity;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TopBandReadout))]
    private int _topBandRows;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BottomBandReadout))]
    private int _bottomBandRows;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LeftSyncReadout))]
    private int _leftSyncMarginPx;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RightMarginReadout))]
    private int _rightMarginPx;

    public bool IsAutoSensitivityEnabled => ProtectNoiseBands && AutoDetectBands;
    public string AutoSensitivityReadout => $"{Math.Round(AutoSensitivity):0}%";
    public string TopBandReadout => $"{TopBandRows} px";
    public string BottomBandReadout => $"{BottomBandRows} px";
    public string LeftSyncReadout => $"{LeftSyncMarginPx} px";
    public string RightMarginReadout => $"{RightMarginPx} px";

    // --- Stage 3: Slant & horizontal phase ---
    [ObservableProperty]
    private bool _slantPhaseEnabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SlantReadout))]
    private double _slantPixels;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhaseReadout))]
    private int _phaseShiftPx;

    public string SlantReadout => $"{SlantPixels:+0.0;-0.0;0.0} px";
    public string PhaseReadout => $"{PhaseShiftPx:+0;-0;0} px";

    // --- Stage 4 & 5: Tone / Levels & Sharpen ---
    [ObservableProperty]
    private bool _toneEnabled = true;

    [ObservableProperty]
    private bool _autoLevels;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BrightnessReadout))]
    private double _brightness;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ContrastReadout))]
    private double _contrast;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaturationReadout))]
    private double _saturation;

    [ObservableProperty]
    private bool _sharpenEnabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SharpenAmountReadout))]
    private double _sharpenAmount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SharpenThresholdReadout))]
    private double _sharpenThreshold = SstvSharpenOptions.DefaultThreshold;

    public string BrightnessReadout => $"{Math.Round(Brightness):+0;-0;0}";
    public string ContrastReadout => $"{Math.Round(Contrast):+0;-0;0}";
    public string SaturationReadout => $"{Math.Round(Saturation):+0;-0;0}";
    public string SharpenAmountReadout => $"{Math.Round(SharpenAmount):0}";
    public string SharpenThresholdReadout => $"{Math.Round(SharpenThreshold):0}";

    // --- Stage 6: Crop & Trim ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DimensionsText))]
    private bool _cropEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CropTopReadout), nameof(DimensionsText))]
    private int _cropTopPx;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CropBottomReadout), nameof(DimensionsText))]
    private int _cropBottomPx;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CropLeftReadout), nameof(DimensionsText))]
    private int _cropLeftPx;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CropRightReadout), nameof(DimensionsText))]
    private int _cropRightPx;

    public string CropTopReadout => $"{CropTopPx} px";
    public string CropBottomReadout => $"{CropBottomPx} px";
    public string CropLeftReadout => $"{CropLeftPx} px";
    public string CropRightReadout => $"{CropRightPx} px";

    // --- Commands ---
    [RelayCommand]
    private void SetCompareSplit() => CompareMode = SstvCompareMode.Split;

    [RelayCommand]
    private void SetCompareProcessed() => CompareMode = SstvCompareMode.Processed;

    [RelayCommand]
    private void SetCompareOriginal() => CompareMode = SstvCompareMode.Original;

    [RelayCommand]
    private void SetPresetLight() => Strength = 15;

    [RelayCommand]
    private void SetPresetDefault() => Strength = SstvDenoiseOptions.DefaultStrength;

    [RelayCommand]
    private void SetPresetStrong() => Strength = 60;

    [RelayCommand]
    private void SetPatch3() => PatchSize = 3;

    [RelayCommand]
    private void SetPatch5() => PatchSize = 5;

    [RelayCommand]
    private void SetPatch7() => PatchSize = 7;

    [RelayCommand]
    private void SnapAutoToSliders()
    {
        _suppressSchedule = true;
        try
        {
            TopBandRows = Math.Clamp(_mask.AutoTopRows, 0, MaxBandRows);
            BottomBandRows = Math.Clamp(_mask.AutoBottomRows, 0, MaxBandRows);
        }
        finally
        {
            _suppressSchedule = false;
        }
        ScheduleRun();
    }

    [RelayCommand]
    private void ResetSlantPhase()
    {
        _suppressSchedule = true;
        try
        {
            SlantPixels = 0;
            PhaseShiftPx = 0;
        }
        finally
        {
            _suppressSchedule = false;
        }
        ScheduleRun();
    }

    [RelayCommand]
    private void ResetToneSharpen()
    {
        _suppressSchedule = true;
        try
        {
            AutoLevels = false;
            Brightness = 0;
            Contrast = 0;
            Saturation = 0;
            SharpenAmount = 0;
            SharpenThreshold = SstvSharpenOptions.DefaultThreshold;
        }
        finally
        {
            _suppressSchedule = false;
        }
        ScheduleRun();
    }

    [RelayCommand]
    private void MatchCropToProtectedBands()
    {
        var top = Math.Max(TopBandRows, _mask.AutoTopRows);
        var bottom = Math.Max(BottomBandRows, _mask.AutoBottomRows);
        CropTopPx = Math.Clamp(top, 0, MaxCropVerticalPx);
        CropBottomPx = Math.Clamp(bottom, 0, MaxCropVerticalPx);
        CropLeftPx = Math.Clamp(_mask.LeftMarginPx, 0, MaxCropHorizontalPx);
        CropRightPx = Math.Clamp(_mask.RightMarginPx, 0, MaxCropHorizontalPx);
        CropEnabled = true;
        RedrawComposite();
    }

    [RelayCommand]
    private void ResetCrop()
    {
        CropEnabled = false;
        CropTopPx = 0;
        CropBottomPx = 0;
        CropLeftPx = 0;
        CropRightPx = 0;
        RedrawComposite();
    }

    [RelayCommand]
    private void ResetAll()
    {
        _suppressSchedule = true;
        try
        {
            DenoiseEnabled = true;
            Strength = SstvDenoiseOptions.DefaultStrength;
            PatchSize = SstvDenoiseOptions.DefaultPatchSize;
            PreserveCleanAreas = true;
            ProtectNoiseBands = true;
            AutoDetectBands = true;
            AutoSensitivity = SstvBandProtectionOptions.DefaultAutoSensitivity;
            TopBandRows = 0;
            BottomBandRows = 0;
            LeftSyncMarginPx = 0;
            RightMarginPx = 0;
            SlantPhaseEnabled = true;
            SlantPixels = 0;
            PhaseShiftPx = 0;
            ToneEnabled = true;
            AutoLevels = false;
            Brightness = 0;
            Contrast = 0;
            Saturation = 0;
            SharpenEnabled = true;
            SharpenAmount = 0;
            SharpenThreshold = SstvSharpenOptions.DefaultThreshold;
            CropEnabled = false;
            CropTopPx = 0;
            CropBottomPx = 0;
            CropLeftPx = 0;
            CropRightPx = 0;
        }
        finally
        {
            _suppressSchedule = false;
        }
        ScheduleRun();
    }

    [RelayCommand]
    private async Task SaveAsCopyAsync()
    {
        ErrorText = "";
        try
        {
            _debounceTimer.Stop();
            CancelPendingRun();
            IsProcessing = true;
            StatusText = _l.Get("Sstv.PostProcess.Processing");

            var options = BuildOptions();
            var result = await Task.Run(() =>
                SstvPostProcessPipeline.Run(_original, options, _lineQuality, applyCrop: true)).ConfigureAwait(true);
            if (_disposed)
                return;

            var copyPath = SstvPostProcessPipeline.BuildCopyPath(
                _sourcePath,
                _fallbackDirectory,
                _receivedUtc,
                _mode,
                _satellite,
                suffix: options.CopySuffix);

            await Task.Run(() => SstvPngWriter.Save(result.Image, copyPath)).ConfigureAwait(true);

            SavedCopyPath = copyPath;
            SavedImage = result.Image;
            Log.Information("SSTV post-processed copy saved to {Path}", copyPath);
            SavedAndReadyToClose?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not save post-processed SSTV copy");
            ErrorText = _l.Get("Sstv.PostProcess.SaveFailed", ex.Message);
        }
        finally
        {
            IsProcessing = false;
        }
    }

    // --- Change hooks ---
    partial void OnCompareModeChanged(SstvCompareMode value) => RedrawComposite();
    partial void OnIsHoldingOriginalChanged(bool value) => RedrawComposite();
    partial void OnSplitRatioChanged(double value) => RedrawComposite();
    partial void OnShowProtectedOverlayChanged(bool value) => RedrawComposite();

    partial void OnCropEnabledChanged(bool value) => RedrawComposite();
    partial void OnCropTopPxChanged(int value) => RedrawComposite();
    partial void OnCropBottomPxChanged(int value) => RedrawComposite();
    partial void OnCropLeftPxChanged(int value) => RedrawComposite();
    partial void OnCropRightPxChanged(int value) => RedrawComposite();

    partial void OnDenoiseEnabledChanged(bool value) => ScheduleRun();
    partial void OnStrengthChanged(double value) => ScheduleRun();
    partial void OnPatchSizeChanged(int value) => ScheduleRun();
    partial void OnPreserveCleanAreasChanged(bool value) => ScheduleRun();
    partial void OnProtectNoiseBandsChanged(bool value) => ScheduleRun();
    partial void OnAutoDetectBandsChanged(bool value) => ScheduleRun();
    partial void OnAutoSensitivityChanged(double value) => ScheduleRun();
    partial void OnTopBandRowsChanged(int value) => ScheduleRun();
    partial void OnBottomBandRowsChanged(int value) => ScheduleRun();
    partial void OnLeftSyncMarginPxChanged(int value) => ScheduleRun();
    partial void OnRightMarginPxChanged(int value) => ScheduleRun();
    partial void OnSlantPhaseEnabledChanged(bool value) => ScheduleRun();
    partial void OnSlantPixelsChanged(double value) => ScheduleRun();
    partial void OnPhaseShiftPxChanged(int value) => ScheduleRun();
    partial void OnToneEnabledChanged(bool value) => ScheduleRun();
    partial void OnAutoLevelsChanged(bool value) => ScheduleRun();
    partial void OnBrightnessChanged(double value) => ScheduleRun();
    partial void OnContrastChanged(double value) => ScheduleRun();
    partial void OnSaturationChanged(double value) => ScheduleRun();
    partial void OnSharpenEnabledChanged(bool value) => ScheduleRun();
    partial void OnSharpenAmountChanged(double value) => ScheduleRun();
    partial void OnSharpenThresholdChanged(double value) => ScheduleRun();

    private void ScheduleRun()
    {
        if (_suppressSchedule || _disposed)
            return;
        _debounceTimer.Stop();
        _debounceTimer.Start();
    }

    private SstvCropOptions BuildCropOptions() => new()
    {
        Enabled = CropEnabled,
        TopPx = CropTopPx,
        BottomPx = CropBottomPx,
        LeftPx = CropLeftPx,
        RightPx = CropRightPx,
    };

    private SstvPostProcessOptions BuildOptions() => new()
    {
        SlantPhase = new SstvSlantPhaseOptions
        {
            Enabled = SlantPhaseEnabled,
            SlantPixels = SlantPixels,
            PhaseShiftPx = PhaseShiftPx,
        },
        BandProtection = new SstvBandProtectionOptions
        {
            Enabled = ProtectNoiseBands,
            AutoDetect = AutoDetectBands,
            AutoSensitivity = AutoSensitivity,
            TopBandRows = TopBandRows,
            BottomBandRows = BottomBandRows,
            LeftSyncMarginPx = LeftSyncMarginPx,
            RightMarginPx = RightMarginPx,
        },
        Denoise = new SstvDenoiseOptions
        {
            Enabled = DenoiseEnabled,
            Strength = Strength,
            PatchSize = PatchSize,
            PreserveCleanAreas = PreserveCleanAreas,
        },
        Tone = new SstvToneOptions
        {
            Enabled = ToneEnabled,
            AutoLevels = AutoLevels,
            Brightness = Brightness,
            Contrast = Contrast,
            Saturation = Saturation,
        },
        Sharpen = new SstvSharpenOptions
        {
            Enabled = SharpenEnabled,
            Amount = SharpenAmount,
            Threshold = SharpenThreshold,
        },
        Crop = BuildCropOptions(),
    };

    private void CancelPendingRun()
    {
        if (_runCts is null)
            return;
        try
        {
            _runCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        _runCts.Dispose();
        _runCts = null;
    }

    private async Task RunPipelineAsync()
    {
        if (_disposed)
            return;

        CancelPendingRun();
        var cts = new CancellationTokenSource();
        _runCts = cts;
        var token = cts.Token;
        var options = BuildOptions();

        IsProcessing = true;
        StatusText = _l.Get("Sstv.PostProcess.Processing");

        try
        {
            // Keep preview full-size so split-wipe stays aligned 1:1; Crop is rendered as a dimmed frame overlay.
            var result = await Task.Run(() =>
                SstvPostProcessPipeline.Run(_original, options, _lineQuality, token, applyCrop: false), token).ConfigureAwait(true);
            if (_disposed || token.IsCancellationRequested)
                return;

            _processed = result.Image;
            _mask = result.ProtectionMask;
            ProtectedSummaryText = _l.Get(
                "Sstv.PostProcess.Bands.Summary",
                _mask.ProtectedRowCount,
                _mask.LeftMarginPx,
                _mask.RightMarginPx);
            StatusText = _l.Get("Sstv.PostProcess.ReadyMs", (int)Math.Max(1, Math.Round(result.Elapsed.TotalMilliseconds)));
            RedrawComposite();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "SSTV post-process preview failed");
            StatusText = ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_runCts, cts))
                IsProcessing = false;
        }
    }

    private void RedrawComposite()
    {
        if (_disposed)
            return;

        var w = _original.Width;
        var h = _original.Height;
        var composite = new SstvImage(w, h);

        var showOriginalOnly = IsHoldingOriginal || CompareMode == SstvCompareMode.Original;
        var showProcessedOnly = !IsHoldingOriginal && CompareMode == SstvCompareMode.Processed;
        var splitX = showOriginalOnly ? w : showProcessedOnly ? 0 : Math.Clamp((int)Math.Round(w * SplitRatio), 0, w);

        var origRgb = _original.Rgb;
        var procRgb = _processed.Rgb;
        var dstRgb = composite.Rgb;
        var stride = w * 3;
        var showOverlay = ProtectNoiseBands && ShowProtectedOverlay;

        var crop = BuildCropOptions();
        var showCrop = crop.HasEffect;
        var showCropFrame = showCrop && !showProcessedOnly;
        var (cropL, cropT, cropW, cropH) = showCrop
            ? SstvPostProcessStages.GetCropBounds(w, h, crop)
            : (0, 0, w, h);
        var cropR = cropL + cropW - 1;
        var cropB = cropT + cropH - 1;

        for (var y = 0; y < h; y++)
        {
            var rowStart = y * stride;
            var rowProtected = y < _mask.ProtectedRows.Length && _mask.ProtectedRows[y];
            for (var x = 0; x < w; x++)
            {
                var o = rowStart + x * 3;
                var src = x < splitX ? origRgb : procRgb;
                byte r = src[o], g = src[o + 1], b = src[o + 2];

                if (showOverlay && (rowProtected || x < _mask.LeftMarginPx || x >= w - _mask.RightMarginPx))
                {
                    var isHatchLine = ((x + y) % 8) < 2;
                    if (isHatchLine)
                    {
                        r = (byte)Math.Min(255, (r * 3 + 245 * 5) / 8);
                        g = (byte)Math.Min(255, (g * 3 + 158 * 5) / 8);
                        b = (byte)Math.Min(255, (b * 3 + 11 * 5) / 8);
                    }
                    else
                    {
                        r = (byte)((r * 6 + 245 * 2) / 8);
                        g = (byte)((g * 6 + 158 * 2) / 8);
                        b = (byte)((b * 6 + 11 * 2) / 8);
                    }
                }

                if (showCropFrame)
                {
                    var outsideCrop = x < cropL || x > cropR || y < cropT || y > cropB;
                    var onCropBorder = !outsideCrop && (x == cropL || x == cropR || y == cropT || y == cropB);
                    if (outsideCrop)
                    {
                        r = (byte)(r * 4 / 10);
                        g = (byte)(g * 4 / 10);
                        b = (byte)(b * 4 / 10);
                    }
                    else if (onCropBorder)
                    {
                        r = 255;
                        g = 255;
                        b = 255;
                    }
                }

                dstRgb[o] = r;
                dstRgb[o + 1] = g;
                dstRgb[o + 2] = b;
            }
        }

        // In Processed-only mode with Crop enabled, show the actual cropped result cleanly.
        var display = showProcessedOnly && showCrop
            ? SstvPostProcessStages.ApplyCrop(composite, crop)
            : composite;
        var dw = display.Width;
        var dh = display.Height;

        ref var target = ref _useA ? ref _previewA : ref _previewB;
        if (target is null || target.PixelSize.Width != dw || target.PixelSize.Height != dh)
        {
            var old = target;
            target = SstvBitmap.Create(display);
            if (old is not null)
            {
                if (ReferenceEquals(PreviewBitmap, old))
                    PreviewBitmap = target;
                old.Dispose();
            }
        }
        else
        {
            SstvBitmap.CopyInto(target, display);
        }

        _useA = !_useA;
        PreviewBitmap = target;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _debounceTimer.Stop();
        CancelPendingRun();
        PreviewBitmap = null;
        _previewA?.Dispose();
        _previewA = null;
        _previewB?.Dispose();
        _previewB = null;
    }
}
