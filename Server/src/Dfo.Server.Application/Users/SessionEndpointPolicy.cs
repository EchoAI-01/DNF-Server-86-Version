using System.Net;
using System.Net.Sockets;
using Dfo.Server.Data.OnlineUsers;

namespace Dfo.Server.Application.Users;

internal static class SessionEndpointPolicy
{
    internal static SessionEndpointObservation Observe(SessionEndpoint report, IPAddress? remote)
    {
        var tcp = Address(remote);
        SessionEndpoint? published = null;
        if (tcp is { A: 127 } local && report.Port != 0)
        {
            // Multiple local A21 instances can report a virtual adapter after discovery times out.
            published = new(0, local, local, report.Port, 1500);
        }
        else if (tcp is { IsUsableUnicast: true } && report.NatType is <= 6 and not 5
            && report.IsValidClientReport)
        {
            // TCP and UDP may leave through different networks. Keep the reported pair intact.
            published = report;
        }
        return new(report, tcp, published);
    }

    private static SessionIpv4Address? Address(IPAddress? address)
    {
        if (address is null) return null;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return new(127, 0, 0, 1);
        if (address.AddressFamily != AddressFamily.InterNetwork) return null;
        var bytes = address.GetAddressBytes();
        return new(bytes[0], bytes[1], bytes[2], bytes[3]);
    }
}
