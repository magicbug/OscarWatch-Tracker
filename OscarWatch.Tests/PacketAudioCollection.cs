namespace OscarWatch.Tests;

/// <summary>
/// Built-in modem tests whose fake soundcard drains in real time. They must not share the
/// CPU with the rest of the suite, or a delayed drain poll can trip the transmit watchdog.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PacketAudioCollection
{
    public const string Name = "PacketAudio";
}
