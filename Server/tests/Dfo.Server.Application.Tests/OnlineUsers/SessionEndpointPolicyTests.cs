using System.Net;
using Dfo.Server.Application.Users;
using Dfo.Server.Data.OnlineUsers;

namespace Dfo.Server.Application.Tests.OnlineUsers;

public sealed class SessionEndpointPolicyTests
{
    [Fact]
    public void Valid_reports_keep_both_candidates_across_dynamic_udp_exits_and_ports()
    {
        var tcp = IPAddress.Parse("203.0.113.9");
        var report = new SessionEndpoint(3, new(192, 168, 1, 9), new(198, 51, 100, 7), 5064, 512);
        foreach (var current in new[] { report, report with { Port = 5065 },
            report with { OuterAddress = new(198, 51, 100, 8) },
            report with { OuterAddress = new(203, 0, 113, 9) } })
        {
            var observation = SessionEndpointPolicy.Observe(current, tcp);
            Assert.Equal(current, observation.Published);
            Assert.Equal(current, observation.Reported);
            Assert.Equal(new SessionIpv4Address(203, 0, 113, 9), observation.TcpAddress);
        }
    }

    [Fact]
    public void Unusable_addresses_stay_unpublished_and_local_instances_keep_their_own_ports()
    {
        var tcp = IPAddress.Parse("203.0.113.9");
        var report = new SessionEndpoint(3, new(192, 168, 1, 9), new(198, 51, 100, 7), 5064, 512);
        Assert.Null(SessionEndpointPolicy.Observe(report with { InnerAddress = default }, tcp).Published);
        Assert.Null(SessionEndpointPolicy.Observe(report with { OuterAddress = new(230, 0, 0, 1) }, tcp).Published);
        Assert.Null(SessionEndpointPolicy.Observe(report, IPAddress.IPv6Any).Published);
        Assert.Null(SessionEndpointPolicy.Observe(report, null).Published);
        Assert.Null(SessionEndpointPolicy.Observe(report with { Port = 0 }, IPAddress.Loopback).Published);
        foreach (ushort port in new ushort[] { 5063, 5064 })
        {
            var local = SessionEndpointPolicy.Observe(report with { NatType = 5, Port = port }, IPAddress.IPv6Loopback);
            Assert.Equal(new SessionEndpoint(0, new(127, 0, 0, 1), new(127, 0, 0, 1), port, 1500),
                local.Published);
        }
    }
}
