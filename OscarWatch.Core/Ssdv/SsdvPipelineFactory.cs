using OscarWatch.Core.Ssdv.Modem;

namespace OscarWatch.Core.Ssdv;

/// <summary>Creates the built-in RF demodulator + satellite framing pipeline for an <see cref="SsdvProfileId"/>.</summary>
public static class SsdvPipelineFactory
{
    public static ISsdvAudioPipeline? Create(SsdvProfileId profile) => profile switch
    {
        SsdvProfileId.Io86Il2p1200 => new Io86Il2pAudioPipeline(),
        SsdvProfileId.HadesFsk => new HadesFskAudioPipeline(),
        SsdvProfileId.GeoscanGfsk9600 => new GeoscanGfsk9600Pipeline(),
        SsdvProfileId.HadesGmsk9600 => new HadesGmsk9600Pipeline(),
        _ => null
    };
}
