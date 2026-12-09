namespace OscarWatch.Core.Sstv;

/// <summary>Settings for the Non-Local Means (NLM) post-processing denoise stage.</summary>
public sealed record SstvDenoiseOptions
{
    public const double DefaultStrength = 28;
    public const double MinStrength = 0;
    public const double MaxStrength = 100;
    public const int DefaultPatchSize = 5;
    public const int DefaultSearchRadius = 5;

    public bool Enabled { get; init; } = true;

    /// <summary>Denoising strength on a 0–100 operator scale. Default 28 keeps clean pictures crisp.</summary>
    public double Strength { get; init; } = DefaultStrength;

    /// <summary>Odd patch side in pixels (3, 5, or 7). Default 5.</summary>
    public int PatchSize { get; init; } = DefaultPatchSize;

    /// <summary>Half-width of the search window in pixels (default 5 → 11 × 11 window).</summary>
    public int SearchRadius { get; init; } = DefaultSearchRadius;

    /// <summary>When true, eases smoothing on low-noise rows so clean pictures are not visibly softened at default strength.</summary>
    public bool PreserveCleanAreas { get; init; } = true;

    public int ClampedPatchRadius() => PatchSize switch
    {
        <= 3 => 1,
        >= 7 => 3,
        _ => 2,
    };

    public int ClampedSearchRadius() => Math.Clamp(SearchRadius, 2, 10);

    public double ClampedStrength() => double.IsFinite(Strength)
        ? Math.Clamp(Strength, MinStrength, MaxStrength)
        : DefaultStrength;
}

/// <summary>Settings for leaving noise-only bands and sync-edge margins untouched during post-processing.</summary>
public sealed record SstvBandProtectionOptions
{
    public const double DefaultAutoSensitivity = 50;
    public const int MaxManualBandRows = 120;
    public const int MaxManualSideMarginPx = 60;

    /// <summary>Master switch for noise-only band and margin protection.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Automatically detect pure noise-only horizontal bands (e.g. AOS/LOS fade bars).</summary>
    public bool AutoDetect { get; init; } = true;

    /// <summary>Auto-detection sensitivity on a 0–100 scale (higher detects milder noise bands).</summary>
    public double AutoSensitivity { get; init; } = DefaultAutoSensitivity;

    /// <summary>Manual top band exclusion in rows (pixels).</summary>
    public int TopBandRows { get; init; }

    /// <summary>Manual bottom band exclusion in rows (pixels).</summary>
    public int BottomBandRows { get; init; }

    /// <summary>Manual left sync-area margin exclusion in pixels.</summary>
    public int LeftSyncMarginPx { get; init; }

    /// <summary>Manual right edge margin exclusion in pixels.</summary>
    public int RightMarginPx { get; init; }
}

/// <summary>
/// Full post-processing configuration for an SSTV picture.
/// Stage order: Slant/Phase → Protected Band Detection → NLM Denoise → Tone/Levels → Sharpen → Crop.
/// </summary>
public sealed record SstvPostProcessOptions
{
    public SstvSlantPhaseOptions SlantPhase { get; init; } = new();
    public SstvBandProtectionOptions BandProtection { get; init; } = new();
    public SstvDenoiseOptions Denoise { get; init; } = new();
    public SstvToneOptions Tone { get; init; } = new();
    public SstvSharpenOptions Sharpen { get; init; } = new();
    public SstvCropOptions Crop { get; init; } = new();

    public bool HasDenoiseEffect => Denoise.Enabled && Denoise.ClampedStrength() > 0;

    public bool HasNonDenoiseEffects =>
        SlantPhase.HasEffect || Tone.HasEffect || Sharpen.HasEffect || Crop.HasEffect;

    public bool HasActiveStages => HasDenoiseEffect || HasNonDenoiseEffects;

    public int ActiveStageCount =>
        (SlantPhase.HasEffect ? 1 : 0)
        + (HasDenoiseEffect ? 1 : 0)
        + (Tone.HasEffect ? 1 : 0)
        + (Sharpen.HasEffect ? 1 : 0)
        + (Crop.HasEffect ? 1 : 0);

    /// <summary>Filename suffix: <c>denoised</c> when only denoising is active, otherwise <c>processed</c>.</summary>
    public string CopySuffix => HasNonDenoiseEffects ? "processed" : "denoised";
}

/// <summary>Pixels excluded from post-processing filters (copied verbatim and excluded from neighbour sampling).</summary>
public sealed class SstvProtectionMask
{
    public SstvProtectionMask(
        bool[] protectedRows,
        int leftMarginPx,
        int rightMarginPx,
        int autoTopRows,
        int autoBottomRows,
        int autoDetectedRowCount)
    {
        ProtectedRows = protectedRows;
        LeftMarginPx = leftMarginPx;
        RightMarginPx = rightMarginPx;
        AutoTopRows = autoTopRows;
        AutoBottomRows = autoBottomRows;
        AutoDetectedRowCount = autoDetectedRowCount;

        var count = 0;
        for (var y = 0; y < protectedRows.Length; y++)
        {
            if (protectedRows[y])
                count++;
        }
        ProtectedRowCount = count;
    }

    public bool[] ProtectedRows { get; }
    public int LeftMarginPx { get; }
    public int RightMarginPx { get; }
    public int AutoTopRows { get; }
    public int AutoBottomRows { get; }
    public int AutoDetectedRowCount { get; }
    public int ProtectedRowCount { get; }

    public bool IsProtected(int x, int y, int width) =>
        (uint)y < (uint)ProtectedRows.Length && ProtectedRows[y]
        || x < LeftMarginPx
        || x >= width - RightMarginPx;

    public static SstvProtectionMask Empty(int height) =>
        new(new bool[height], 0, 0, 0, 0, 0);
}

/// <summary>Result of running <see cref="SstvPostProcessPipeline"/> on an <see cref="SstvImage"/>.</summary>
public sealed record SstvPostProcessResult(
    SstvImage Image,
    SstvProtectionMask ProtectionMask,
    TimeSpan Elapsed);

/// <summary>
/// Runs enabled post-processing stages on a saved or completed SSTV picture without mutating
/// the original <see cref="SstvImage"/>.
/// </summary>
public static class SstvPostProcessPipeline
{
    /// <summary>
    /// Runs the configured post-processing stages. Pass <paramref name="applyCrop"/> = <c>false</c>
    /// during live preview so the full frame stays aligned for split-wipe comparison while rendering
    /// the crop frame overlay; pass <c>true</c> (default) when saving the final copy.
    /// </summary>
    public static SstvPostProcessResult Run(
        SstvImage source,
        SstvPostProcessOptions options,
        IReadOnlyList<SstvLineQuality>? lineQuality = null,
        CancellationToken cancellationToken = default,
        bool applyCrop = true)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);

        var started = DateTime.UtcNow;
        cancellationToken.ThrowIfCancellationRequested();

        // 1. Slant & horizontal phase alignment
        var current = options.SlantPhase.HasEffect
            ? SstvPostProcessStages.ApplySlantAndPhase(source, options.SlantPhase)
            : source.Clone();
        cancellationToken.ThrowIfCancellationRequested();

        // 2. Noise-only band & sync margin mask
        var mask = SstvNoiseBandDetector.BuildMask(current, options.BandProtection, lineQuality);
        cancellationToken.ThrowIfCancellationRequested();

        // 3. Non-Local Means denoise
        if (options.HasDenoiseEffect)
            current = SstvPictureDenoiser.Denoise(current, options.Denoise, mask, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        // 4. Tone / Levels (auto-levels, brightness, contrast, saturation)
        if (options.Tone.HasEffect)
            current = SstvPostProcessStages.ApplyTone(current, options.Tone, mask);
        cancellationToken.ThrowIfCancellationRequested();

        // 5. Unsharp-mask sharpen
        if (options.Sharpen.HasEffect)
            current = SstvPostProcessStages.ApplySharpen(current, options.Sharpen, mask);
        cancellationToken.ThrowIfCancellationRequested();

        // 6. Optional crop/trim
        if (applyCrop && options.Crop.HasEffect)
            current = SstvPostProcessStages.ApplyCrop(current, options.Crop);

        return new SstvPostProcessResult(current, mask, DateTime.UtcNow - started);
    }

    /// <summary>
    /// Builds a non-colliding copy path beside <paramref name="sourcePath"/> (or inside <paramref name="fallbackDirectory"/>
    /// when the picture has not yet been saved), always leaving the original file untouched.
    /// </summary>
    public static string BuildCopyPath(
        string? sourcePath,
        string fallbackDirectory,
        DateTime receivedUtc,
        SstvMode? mode,
        string? satellite,
        string suffix = "denoised")
    {
        string dir;
        string baseStem;
        if (!string.IsNullOrWhiteSpace(sourcePath))
        {
            dir = Path.GetDirectoryName(sourcePath) ?? fallbackDirectory;
            baseStem = Path.GetFileNameWithoutExtension(sourcePath);
            // Avoid stacking "_denoised_denoised" when re-processing a copy.
            var tag = "_" + suffix;
            if (!baseStem.EndsWith(tag, StringComparison.OrdinalIgnoreCase))
                baseStem += tag;
        }
        else
        {
            dir = fallbackDirectory;
            var stem = mode is not null
                ? SstvPaths.PictureStem(receivedUtc, mode, satellite)
                : $"{receivedUtc:yyyyMMdd_HHmmss}Z_sstv";
            baseStem = $"{stem}_{suffix}";
        }

        var candidate = Path.Combine(dir, baseStem + ".png");
        for (var n = 2; File.Exists(candidate); n++)
            candidate = Path.Combine(dir, $"{baseStem}_{n}.png");
        return candidate;
    }
}
