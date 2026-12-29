namespace OscarWatch.Core.Radio;

/// <summary>
/// How long frequency-panel PTT (and Remote Link PTT) may stay keyed before OscarWatch unkeys.
/// </summary>
public static class FrequencyPanelPttTimeout
{
    /// <summary>Historical watchdog: 3 minutes.</summary>
    public const int DefaultSeconds = 180;

    public const int MinSeconds = 10;

    /// <summary>A typical LEO pass is about 10 to 15 minutes.</summary>
    public const int MaxSeconds = 600;

    /// <summary>
    /// 0 or negative (missing settings.json key) keeps the historical 3 minute default.
    /// </summary>
    public static int ResolveSeconds(int seconds) =>
        seconds <= 0 ? DefaultSeconds : Math.Clamp(seconds, MinSeconds, MaxSeconds);

    public static TimeSpan Resolve(int seconds) =>
        TimeSpan.FromSeconds(ResolveSeconds(seconds));
}
