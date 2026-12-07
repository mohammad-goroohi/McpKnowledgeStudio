using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace MCPManager.Core.Utilities;

/// <summary>
/// Represents an active IPv4 address bound to a local network interface.
/// </summary>
public sealed record NetworkAdapterIpInfo(string IpAddress, string AdapterName)
{
    public string DisplayLabel => string.IsNullOrWhiteSpace(IpAddress)
        ? AdapterName
        : $"{IpAddress}  ({AdapterName})";

    public override string ToString() => DisplayLabel;
}

/// <summary>
/// Discovers active local IPv4 network interface addresses and validates bindable IPs.
/// </summary>
public static class NetworkInterfaceHelper
{
    public static IReadOnlyList<NetworkAdapterIpInfo> GetAvailableIpv4Addresses()
    {
        var results = new List<NetworkAdapterIpInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
                continue;

            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                continue;

            IPInterfaceProperties props;
            try
            {
                props = nic.GetIPProperties();
            }
            catch
            {
                continue;
            }

            foreach (var unicast in props.UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork)
                    continue;

                if (IPAddress.IsLoopback(unicast.Address))
                    continue;

                var ipText = unicast.Address.ToString();
                // Skip APIPA link-local 169.254.x.x if not usable? Keep or deprioritize; skip 169.254.x.x only if desired, or keep standard non-loopback IPv4.
                if (ipText.StartsWith("169.254.", StringComparison.Ordinal))
                    continue;

                if (seen.Add(ipText))
                {
                    results.Add(new NetworkAdapterIpInfo(ipText, nic.Name));
                }
            }
        }

        return results;
    }

    public static bool TryParseNonLoopbackIpv4(string? ipString, out IPAddress? address)
    {
        address = null;
        if (string.IsNullOrWhiteSpace(ipString))
            return false;

        if (!IPAddress.TryParse(ipString.Trim(), out var parsed))
            return false;

        if (parsed.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(parsed) || parsed.Equals(IPAddress.Any))
            return false;

        address = parsed;
        return true;
    }

    /// <summary>
    /// Determines whether an HTTP connection arrived on a loopback local IP address (localhost / 127.0.0.1 / ::1).
    /// Requests targeting a bound NIC IP address return false even when initiated from the same machine.
    /// </summary>
    public static bool IsLoopbackLocalAddress(IPAddress? localIpAddress, IPAddress? remoteIpAddress)
    {
        if (localIpAddress is not null)
        {
            if (localIpAddress.IsIPv4MappedToIPv6)
            {
                localIpAddress = localIpAddress.MapToIPv4();
            }
            return IPAddress.IsLoopback(localIpAddress);
        }

        if (remoteIpAddress is not null)
        {
            if (remoteIpAddress.IsIPv4MappedToIPv6)
            {
                remoteIpAddress = remoteIpAddress.MapToIPv4();
            }
            return IPAddress.IsLoopback(remoteIpAddress);
        }

        return false;
    }
}
