namespace OscarWatch.Hardware;

/// <summary>
/// Process-wide transmit state for features that do not hold references to each other.
/// </summary>
public static class TransmitActivity
{
    private static int _sstv;
    private static int _tests;
    private static int _voice;

    /// <summary>An SSTV picture is being sent.</summary>
    public static bool SstvTransmitting => Volatile.Read(ref _sstv) > 0;

    /// <summary>Remote Link voice has the uplink keyed.</summary>
    public static bool VoiceTransmitting => Volatile.Read(ref _voice) > 0;

    /// <summary>A PTT test or test tone is running.</summary>
    public static bool TestRunning => Volatile.Read(ref _tests) > 0;

    /// <summary>Raised when standby or shutdown needs every SSTV transmission off the air now.</summary>
    internal static event Action? SstvAbortRequested;

    public static void AbortSstv() => SstvAbortRequested?.Invoke();

    /// <summary>Whether the frequency panel PTT must stay off.</summary>
    public static bool BlocksOtherTransmitters(Func<bool> othersBusy) =>
        SstvTransmitting || VoiceTransmitting || othersBusy();

    internal static void SstvStarted() => Interlocked.Increment(ref _sstv);
    internal static void SstvEnded() => Interlocked.Decrement(ref _sstv);
    internal static void TestStarted() => Interlocked.Increment(ref _tests);
    internal static void TestEnded() => Interlocked.Decrement(ref _tests);
    internal static void VoiceStarted() => Interlocked.Increment(ref _voice);
    internal static void VoiceEnded() => Interlocked.Decrement(ref _voice);
}
