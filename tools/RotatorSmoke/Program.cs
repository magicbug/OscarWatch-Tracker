using System.Text.Json;
using OscarWatch.Core.Models;
using OscarWatch.Core.Rotator;
using OscarWatch.Rotator;

// Live GS-232 smoke: read position, nudge a few degrees near south (away from north),
// then return to park. Prints whether the end-stop guard would arm for this config.

var appData = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
    "OscarWatch",
    "settings.json");

var settings = LoadRotatorSettings(appData, args);
Console.WriteLine(
    "Rotator smoke: {0} {1} @ {2} baud, range {3}, end-stop {4}°, Smart450 eligible={5}, guard={6}",
    settings.Type,
    settings.Port,
    settings.BaudRate,
    settings.AzimuthRange,
    settings.AzimuthEndStopDeg,
    settings.SupportsSmartAzimuth450,
    settings.UsesAzimuthEndStopGuard);

using var driver = RotatorDriverFactory.Create(settings);
driver.Open();

var (startAz, startEl) = RequirePosition(driver);
Console.WriteLine($"Start: az {startAz:0.#} el {startEl ?? 0:0.#}");

var nudgeAz = Math.Clamp(startAz - 5, 90, 270);
var nudgeEl = startEl ?? 0;
Console.WriteLine($"Nudge to az {nudgeAz:0.#} el {nudgeEl:0.#}");
driver.SetPosition(nudgeAz, nudgeEl, settings);
var mid = WaitUntilNear(driver, nudgeAz, nudgeEl, timeoutSeconds: 45);
Console.WriteLine($"After nudge: az {mid.Az:0.#} el {mid.El:0.#}");

var parkAz = settings.ParkAzimuthDeg;
var parkEl = settings.IsAzimuthOnly ? 0 : settings.ParkElevationDeg;
Console.WriteLine($"Park to az {parkAz:0.#} el {parkEl:0.#}");
driver.SetPosition(parkAz, parkEl, settings);
var end = WaitUntilNear(driver, parkAz, parkEl, timeoutSeconds: 45);
Console.WriteLine($"After park: az {end.Az:0.#} el {end.El:0.#}");

if (RotatorAzimuthPlanner.CompassSeparationDeg(end.Az, parkAz) > 3)
{
    Console.Error.WriteLine($"FAIL: did not arrive near park (wanted {parkAz:0.#}, got {end.Az:0.#}).");
    return 1;
}

if (settings.UsesAzimuthEndStopGuard && settings.AzimuthEndStopDeg == 0)
{
    Console.Error.WriteLine("FAIL: north end-stop still arms the hold (expected guard off).");
    return 1;
}

Console.WriteLine("PASS: rotator moved and returned; north-stop guard is off for this config.");
return 0;

static RotatorSettings LoadRotatorSettings(string settingsPath, string[] args)
{
    if (!File.Exists(settingsPath))
        throw new FileNotFoundException("OscarWatch settings.json not found.", settingsPath);

    using var doc = JsonDocument.Parse(File.ReadAllText(settingsPath));
    var rot = doc.RootElement.GetProperty("rotator");
    var portOverride = args.FirstOrDefault(a => a.StartsWith("--port=", StringComparison.OrdinalIgnoreCase));
    var port = portOverride is null
        ? rot.GetProperty("port").GetString() ?? ""
        : portOverride["--port=".Length..];

    return new RotatorSettings
    {
        Enabled = true,
        Type = RotatorType.YaesuGs232,
        TransportKind = RotatorTransportKind.Serial,
        Port = port,
        BaudRate = rot.TryGetProperty("baudRate", out var baud) ? baud.GetInt32() : 9600,
        CommandGapMs = rot.TryGetProperty("commandGapMs", out var gap) ? gap.GetInt32() : 200,
        AzimuthRange = ParseAzimuthRange(rot),
        AzimuthEndStopDeg = rot.TryGetProperty("azimuthEndStopDeg", out var stop) ? stop.GetInt32() : 0,
        ElevationRange = RotatorElevationRange.Deg90,
        TrackStartElevationDeg = -5,
        ParkAzimuthDeg = rot.TryGetProperty("parkAzimuthDeg", out var parkAz) ? parkAz.GetDouble() : 180,
        ParkElevationDeg = rot.TryGetProperty("parkElevationDeg", out var parkEl) ? parkEl.GetDouble() : 0,
        ParkAfterPass = false,
        SmartAzimuth450 = rot.TryGetProperty("smartAzimuth450", out var smart) && smart.GetBoolean(),
        MovementThresholdDeg = 1
    };
}

static RotatorAzimuthRange ParseAzimuthRange(JsonElement rot)
{
    if (!rot.TryGetProperty("azimuthRange", out var range))
        return RotatorAzimuthRange.Deg450;
    return range.GetString() switch
    {
        "deg360" => RotatorAzimuthRange.Deg360,
        _ => RotatorAzimuthRange.Deg450
    };
}

static (double Az, double? El) RequirePosition(IRotatorDriver driver)
{
    var (az, el) = driver.GetPositionDegrees();
    if (az is null)
        throw new InvalidOperationException("No azimuth feedback from the rotator.");
    return (az.Value, el);
}

static (double Az, double El) WaitUntilNear(
    IRotatorDriver driver,
    double targetAz,
    double targetEl,
    int timeoutSeconds)
{
    var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
    double lastAz = targetAz;
    double lastEl = targetEl;
    while (DateTime.UtcNow < deadline)
    {
        var (az, el) = RequirePosition(driver);
        lastAz = az;
        lastEl = el ?? targetEl;
        if (RotatorAzimuthPlanner.CompassSeparationDeg(az, targetAz) <= 2
            && Math.Abs(lastEl - targetEl) <= 2)
        {
            return (lastAz, lastEl);
        }

        Thread.Sleep(500);
    }

    throw new TimeoutException(
        $"Timed out waiting for az {targetAz:0.#} el {targetEl:0.#} (last az {lastAz:0.#} el {lastEl:0.#}).");
}
