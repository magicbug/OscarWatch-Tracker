using OscarWatch.Core.Models;

namespace OscarWatch.Rotator;

/// <summary>
/// Performs a read-only connection probe (<c>Open()</c> + <c>GetPosition()</c>) against a
/// network rotator endpoint without issuing stop or motion-control commands.
/// </summary>
public static class RotatorNetworkConnectionTester
{
    public static RotatorConnectionTestResult Test(
        RotatorSettings settings,
        Func<RotatorSettings, IRotatorDriver>? driverFactory = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (!settings.UsesNetworkEndpoint || !settings.HasConfiguredEndpoint)
        {
            return new RotatorConnectionTestResult(
                RotatorConnectionTestOutcome.Failed,
                null,
                null,
                "Invalid network host or port.");
        }

        try
        {
            var factory = driverFactory ?? RotatorDriverFactory.CreateForProbe;
            using var driver = factory(settings);
            driver.Open();
            var (az, el) = driver.ProbePosition();
            return BuildPositionResult(settings, az, el);
        }
        catch (RotatorPositionRejectedException ex)
        {
            return new RotatorConnectionTestResult(
                RotatorConnectionTestOutcome.ConnectedPositionFailed,
                null,
                null,
                ex.Message);
        }
        catch (Exception ex)
        {
            return new RotatorConnectionTestResult(
                RotatorConnectionTestOutcome.Failed,
                null,
                null,
                ex.Message);
        }
    }

    internal static RotatorConnectionTestResult BuildPositionResult(
        RotatorSettings settings,
        int? azimuthDeg,
        int? elevationDeg)
    {
        var hasPosition = settings.IsAzimuthOnly
            ? azimuthDeg is not null
            : azimuthDeg is not null && elevationDeg is not null;

        return hasPosition
            ? new RotatorConnectionTestResult(
                RotatorConnectionTestOutcome.ConnectedWithPosition,
                azimuthDeg,
                settings.IsAzimuthOnly ? null : elevationDeg,
                null)
            : new RotatorConnectionTestResult(
                RotatorConnectionTestOutcome.ConnectedNoPosition,
                azimuthDeg,
                elevationDeg,
                null);
    }
}
