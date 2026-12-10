using OscarWatch.Core.Models;
using OscarWatch.Core.Terminal;

namespace OscarWatch.Core.Recording;

/// <summary>
/// Chooses which PortAudio input pass recording should open.
/// Cross-band sat modes use Settings → Recording. Packet digipeater modes leave
/// satellite mode on many radios, so audio moves to the Terminal soundcard path.
/// </summary>
public static class PassRecordingCaptureDevice
{
    /// <summary>
    /// Effective capture identity for this pass tick. Packet/APRS modes prefer Terminal
    /// built-in input when it is configured; otherwise the main recording device is used.
    /// </summary>
    public static (string DeviceId, string DeviceDisplayName, bool UsingTerminalInput) Resolve(
        PassRecordingSettings recording,
        TerminalBuiltInModemSettings? terminalBuiltIn,
        string? selectedModeType)
    {
        ArgumentNullException.ThrowIfNull(recording);

        if (TerminalSatelliteProfiles.IsDigipeaterModeType(selectedModeType)
            && HasConfiguredInput(terminalBuiltIn))
        {
            return (
                terminalBuiltIn!.InputDeviceId?.Trim() ?? "",
                terminalBuiltIn.InputDeviceDisplayName?.Trim() ?? "",
                true);
        }

        return (
            recording.DeviceId?.Trim() ?? "",
            recording.DeviceDisplayName?.Trim() ?? "",
            false);
    }

    /// <summary>
    /// True when an active recording was opened on a different capture device than
    /// <paramref name="deviceId"/> / <paramref name="deviceDisplayName"/>.
    /// </summary>
    public static bool ActiveDeviceDiffers(
        string? activeDeviceId,
        string? activeDeviceDisplayName,
        string deviceId,
        string deviceDisplayName)
    {
        var activeKey = DeviceKey(activeDeviceId, activeDeviceDisplayName);
        var wantedKey = DeviceKey(deviceId, deviceDisplayName);
        if (activeKey.Length == 0 || wantedKey.Length == 0)
            return false;

        return !string.Equals(activeKey, wantedKey, StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasConfiguredInput(TerminalBuiltInModemSettings? terminalBuiltIn) =>
        terminalBuiltIn is not null
        && (!string.IsNullOrWhiteSpace(terminalBuiltIn.InputDeviceId)
            || !string.IsNullOrWhiteSpace(terminalBuiltIn.InputDeviceDisplayName));

    private static string DeviceKey(string? deviceId, string? deviceDisplayName)
    {
        var id = deviceId?.Trim() ?? "";
        if (id.Length > 0)
            return id;

        return deviceDisplayName?.Trim() ?? "";
    }
}
