namespace OscarWatch.Core.Models;

/// <summary>Optional forwarding of newly logged contacts to N3FJP Amateur Contact Log. Off unless the operator turns it on.</summary>
public sealed class N3fjpSettings
{
    public const string DefaultHost = "127.0.0.1";
    public const int DefaultPort = 1100;
    public const int MinPort = 1;
    public const int MaxPort = 65535;
    public const string MinimumApiVersion = "2.0";

    public bool Enabled { get; set; }

    /// <summary>
    /// When set, the N3FJP ADIF uses LoTW satellite names (ISS becomes ARISS).
    /// The logbook itself keeps the common name. Off unless the operator turns it on.
    /// </summary>
    public bool LotwSatelliteNames { get; set; }

    public string Host { get; set; } = DefaultHost;

    public int Port { get; set; } = DefaultPort;

    public static bool IsValidPort(int port) => port is >= MinPort and <= MaxPort;

    public static bool IsValidHost(string? host) => !string.IsNullOrWhiteSpace(host);
}
