using OscarWatch.Core.Models;
using OscarWatch.Core.Recording;
using OscarWatch.Core.Terminal;

namespace OscarWatch.Tests.Recording;

public sealed class PassRecordingCaptureDeviceTests
{
    private static PassRecordingSettings SatRecording => new()
    {
        Enabled = true,
        DeviceId = "DAX RX 1",
        DeviceDisplayName = "DAX Audio RX 1"
    };

    private static TerminalBuiltInModemSettings TerminalInput => new()
    {
        InputDeviceId = "USB Audio CODEC",
        InputDeviceDisplayName = "Microphone (USB Audio CODEC)"
    };

    [Theory]
    [InlineData("APRS")]
    [InlineData("Packet")]
    [InlineData("Digipeater (1k2 AFSK)")]
    public void Packet_modes_use_terminal_input_when_configured(string modeType)
    {
        var (id, name, usingTerminal) = PassRecordingCaptureDevice.Resolve(
            SatRecording,
            TerminalInput,
            modeType);

        Assert.True(usingTerminal);
        Assert.Equal("USB Audio CODEC", id);
        Assert.Equal("Microphone (USB Audio CODEC)", name);
    }

    [Theory]
    [InlineData("FM Voice")]
    [InlineData("SSB")]
    [InlineData("Telemetry GMSK9k6")]
    [InlineData(null)]
    public void Non_packet_modes_keep_settings_recording_device(string? modeType)
    {
        var (id, name, usingTerminal) = PassRecordingCaptureDevice.Resolve(
            SatRecording,
            TerminalInput,
            modeType);

        Assert.False(usingTerminal);
        Assert.Equal("DAX RX 1", id);
        Assert.Equal("DAX Audio RX 1", name);
    }

    [Fact]
    public void Packet_mode_falls_back_when_terminal_input_is_empty()
    {
        var (id, name, usingTerminal) = PassRecordingCaptureDevice.Resolve(
            SatRecording,
            new TerminalBuiltInModemSettings(),
            "APRS");

        Assert.False(usingTerminal);
        Assert.Equal("DAX RX 1", id);
        Assert.Equal("DAX Audio RX 1", name);
    }

    [Fact]
    public void ActiveDeviceDiffers_detects_switch_to_terminal()
    {
        Assert.True(PassRecordingCaptureDevice.ActiveDeviceDiffers(
            "DAX RX 1",
            "DAX Audio RX 1",
            "USB Audio CODEC",
            "Microphone (USB Audio CODEC)"));
    }

    [Fact]
    public void ActiveDeviceDiffers_is_false_for_same_device()
    {
        Assert.False(PassRecordingCaptureDevice.ActiveDeviceDiffers(
            "USB Audio CODEC",
            "Microphone (USB Audio CODEC)",
            "USB Audio CODEC",
            "Microphone (USB Audio CODEC)"));
    }
}
