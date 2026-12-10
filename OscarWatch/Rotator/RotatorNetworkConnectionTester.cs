using OscarWatch.Core.Models;

namespace OscarWatch.Rotator;

public enum RotatorConnectionTestOutcome
{
    ConnectedWithPosition,
    ConnectedNoPosition,
    Failed
}

public readonly record struct RotatorConnectionTestResult(
    RotatorConnectionTestOutcome Outcome,
    int? AzimuthDeg,
    int? ElevationDeg,
    string? ErrorMessage);

/// <summary>
/// Performs a read-only connection probe (<c>Open()</c> + <c>GetPosition()</c>) against a
/// network rotator endpoint without commanding any movement.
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
            var factory = driverFactory ?? RotatorDriverFactory.Create;
            using var driver = factory(settings);
            driver.Open();
            var (az, el) = driver.GetPosition();

            var hasPosition = settings.IsAzimuthOnly
                ? az is not null
                : az is not null && el is not null;

            return hasPosition
                ? new RotatorConnectionTestResult(
                    RotatorConnectionTestOutcome.ConnectedWithPosition,
                    az,
                    settings.IsAzimuthOnly ? null : el,
                    null)
                : new RotatorConnectionTestResult(
                    RotatorConnectionTestOutcome.ConnectedNoPosition,
                    az,
                    el,
                    null);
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
}
