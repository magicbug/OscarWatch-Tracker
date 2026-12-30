using OscarWatch.Recording;

namespace OscarWatch.Tests;

public sealed class PortAudioRecordingServiceTests
{
    [Fact]
    public void IsAvailable_is_provisional_before_TryInitialize()
    {
        using var service = new PortAudioRecordingService();

        Assert.True(service.IsAvailable);
        Assert.Null(service.UnavailableReason);
    }

    [Fact]
    public void Audio_callback_does_not_ask_PortAudio_to_stop_while_capture_is_stopping()
    {
        using var service = new PortAudioRecordingService();
        var method = typeof(PortAudioRecordingService).GetMethod(
            "OnAudioCallback",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(method);

        // Not capturing: the state the callback sees between clearing _captureActive and Stream.Stop.
        var result = method!.Invoke(
            service,
            [IntPtr.Zero, IntPtr.Zero, 256u, new PortAudioSharp.StreamCallbackTimeInfo(), default(PortAudioSharp.StreamCallbackFlags), IntPtr.Zero]);

        Assert.Equal(PortAudioSharp.StreamCallbackResult.Continue, result);
    }

    [Fact]
    public void TryInitialize_reports_availability_without_throwing()
    {
        using var service = new PortAudioRecordingService();

        var initialized = service.TryInitialize();

        Assert.Equal(initialized, service.IsAvailable);
        if (!initialized)
            Assert.False(string.IsNullOrWhiteSpace(service.UnavailableReason));
        else
            Assert.Null(service.UnavailableReason);
    }
}
