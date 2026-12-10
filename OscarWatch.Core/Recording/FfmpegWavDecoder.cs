namespace OscarWatch.Core.Recording;

public sealed record FfmpegDecodeResult(bool Success, string? WavPath, string? Error);

/// <summary>
/// Decodes MP3 (or other compressed audio) to a temporary 16-bit PCM WAV for playback.
/// </summary>
public sealed class FfmpegWavDecoder
{
    private static readonly TimeSpan MinTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan MaxTimeout = TimeSpan.FromMinutes(15);
    private const long BytesPerExtraMinute = 8L * 1024 * 1024;

    private readonly IExternalProcessRunner _runner;
    private readonly FfmpegLocator _locator;

    public FfmpegWavDecoder(IExternalProcessRunner? runner = null, FfmpegLocator? locator = null)
    {
        _runner = runner ?? new ProcessExternalProcessRunner();
        _locator = locator ?? new FfmpegLocator(_runner);
    }

    public static IReadOnlyList<string> BuildArguments(string inputPath, string wavPath) =>
    [
        "-hide_banner",
        "-loglevel",
        "error",
        "-y",
        "-i",
        inputPath,
        "-acodec",
        "pcm_s16le",
        wavPath
    ];

    public static TimeSpan EstimateTimeout(long inputBytes)
    {
        if (inputBytes <= 0)
            return MinTimeout;

        var extraMinutes = inputBytes / BytesPerExtraMinute;
        var timeout = MinTimeout + TimeSpan.FromMinutes(extraMinutes);
        return timeout > MaxTimeout ? MaxTimeout : timeout;
    }

    public async Task<FfmpegDecodeResult> DecodeToTempWavAsync(
        string inputPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(inputPath))
            return new FfmpegDecodeResult(false, null, "Input path is empty.");

        if (!File.Exists(inputPath))
            return new FfmpegDecodeResult(false, null, "The audio file was not found.");

        var probe = await _locator.ProbeAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!probe.IsAvailable || string.IsNullOrWhiteSpace(probe.ExecutablePath))
        {
            return new FfmpegDecodeResult(
                false,
                null,
                probe.Detail ?? "ffmpeg was not found on PATH.");
        }

        long inputBytes;
        try
        {
            inputBytes = new FileInfo(inputPath).Length;
        }
        catch (Exception ex)
        {
            return new FfmpegDecodeResult(false, null, ex.Message);
        }

        var wavPath = Path.Combine(Path.GetTempPath(), $"oscarwatch-play-{Guid.NewGuid():N}.wav");
        var result = await _runner.RunAsync(
            probe.ExecutablePath,
            BuildArguments(inputPath, wavPath),
            EstimateTimeout(inputBytes),
            cancellationToken).ConfigureAwait(false);

        if (result.TimedOut)
        {
            TryDelete(wavPath);
            return new FfmpegDecodeResult(false, null, "ffmpeg timed out while decoding.");
        }

        if (result.ExitCode != 0)
        {
            TryDelete(wavPath);
            var detail = string.IsNullOrWhiteSpace(result.StandardError)
                ? $"ffmpeg exited with code {result.ExitCode}."
                : result.StandardError.Trim();
            return new FfmpegDecodeResult(false, null, detail);
        }

        try
        {
            var info = new FileInfo(wavPath);
            if (!info.Exists || info.Length <= 0)
            {
                TryDelete(wavPath);
                return new FfmpegDecodeResult(false, null, "ffmpeg did not produce a WAV file.");
            }
        }
        catch (Exception ex)
        {
            TryDelete(wavPath);
            return new FfmpegDecodeResult(false, null, ex.Message);
        }

        return new FfmpegDecodeResult(true, wavPath, null);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Temp file; the OS cleans up eventually.
        }
    }
}
