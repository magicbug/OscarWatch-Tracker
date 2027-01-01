using Microsoft.Extensions.DependencyInjection;
using OscarWatch.Core.Orbit;
using OscarWatch.Core.Services;
using OscarWatch.Core.Sstv.Tx;
using OscarWatch.Hardware;
using OscarWatch.Services;
using OscarWatch.ViewModels;

namespace OscarWatch.Sstv;

/// <summary>Station services the SSTV transmit tab reads.</summary>
public sealed class SstvTxEnvironment(IServiceProvider services)
{
    public PttSessionMarker CreateMarker() =>
        PttSessionMarker.ForSstv(services.GetRequiredService<ISettingsService>().SettingsPath);

    public ISstvTxAudio CreateAudio() => new SstvTxAudio();

    public QsoLogbookEntryBridge? Logbook => services.GetService<QsoLogbookEntryBridge>();

    public bool OthersTransmitting() =>
        TransmitActivity.TestRunning
        || TransmitActivity.VoiceTransmitting
        || services.GetService<MainViewModel>()?.OtherThanSstvTransmitting() == true;

    public Core.Models.RigSettings EffectiveRig(Core.Models.RigSettings rig) =>
        services.GetService<DualRadioLegSwapState>()?.Resolve(rig) ?? rig;

    public TimeSpan? TimeToLos(string? norad)
    {
        var propagator = services.GetService<IOrbitPropagator>();
        if (string.IsNullOrWhiteSpace(norad) || propagator is null || !propagator.HasSatellite(norad))
            return null;
        var site = services.GetRequiredService<ISettingsService>().Current.GroundStation;
        var now = DateTime.UtcNow;
        try
        {
            return SstvTxGate.TimeToLos(
                t => propagator.GetLookAngles(norad, site, now + t, includeRangeRate: false).ElevationDeg,
                SstvTxGate.MaxTransmission);
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "SSTV time to LOS estimate failed");
            return null;
        }
    }
}
