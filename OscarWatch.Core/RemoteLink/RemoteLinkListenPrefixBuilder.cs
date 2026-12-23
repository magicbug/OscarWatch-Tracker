using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using OscarWatch.Core.Models;

namespace OscarWatch.Core.RemoteLink;

public static class RemoteLinkListenPrefixBuilder
{
    public static IReadOnlyList<string> BuildWebSocketEndpoints(RemoteLinkSettings settings)
    {
        var port = RemoteLinkSettings.NormalizePort(settings.Port);
        var endpoints = new List<string> { Format(IPAddress.Loopback, port) };
        if (!settings.AllowLanClients)
            return endpoints;

        foreach (var address in GetLocalLanIPv4Addresses())
        {
            var endpoint = Format(address, port);
            if (!endpoints.Contains(endpoint, StringComparer.OrdinalIgnoreCase))
                endpoints.Add(endpoint);
        }

        return endpoints;
    }

    public static string FormatEndpointPreview(RemoteLinkSettings settings) =>
        string.Join(Environment.NewLine, BuildWebSocketEndpoints(settings));

    public static string DescribeBindFailure(Exception ex)
    {
        var message = ex.Message;
        if (message.Contains("address already in use", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Only one usage of each socket address", StringComparison.OrdinalIgnoreCase))
        {
            return "The port is already in use. Choose another Remote Link port.";
        }

        if (message.Contains("Access is denied", StringComparison.OrdinalIgnoreCase)
            || message.Contains("conflicts with an existing registration", StringComparison.OrdinalIgnoreCase))
        {
            return "The system denied binding on the network interface. Ensure the port is free.";
        }

        return message;
    }

    private static string Format(IPAddress address, int port) =>
        $"ws://{address}:{port}{RemoteLinkProtocol.Path}";

    private static IEnumerable<IPAddress> GetLocalLanIPv4Addresses()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
                continue;
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;

            foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork)
                    continue;
                if (IPAddress.IsLoopback(unicast.Address))
                    continue;

                var bytes = unicast.Address.GetAddressBytes();
                if (bytes.Length == 4 && bytes[0] == 169 && bytes[1] == 254)
                    continue;

                if (seen.Add(unicast.Address.ToString()))
                    yield return unicast.Address;
            }
        }
    }
}
