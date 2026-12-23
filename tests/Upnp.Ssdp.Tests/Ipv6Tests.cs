using System.Net;
using Xunit;

namespace Upnp.Ssdp.Tests;

public class Ipv6Tests
{
    private static readonly LocalEndpointInfo LinkLocal = new(IPAddress.Parse("fe80::2%3"), 64, 3, "lan6");
    private static readonly LocalEndpointInfo UniqueLocal = new(IPAddress.Parse("fd12::2"), 64, 3, "lan6");

    [Fact]
    public void Group_and_host_follow_the_address_scope()
    {
        Assert.Equal(("239.255.255.250:1900", "239.255.255.250:1900"), Group(FakeInterfaces.Lan));
        Assert.Equal(("[ff02::c%3]:1900", "[FF02::C]:1900"), Group(LinkLocal));
        Assert.Equal(("[ff05::c]:1900", "[FF05::C]:1900"), Group(UniqueLocal));

        static (string, string) Group(LocalEndpointInfo endpoint)
        {
            var (destination, host) = SsdpGroup.For(endpoint);
            return (destination.ToString(), host);
        }
    }

    [Fact]
    public async Task Link_local_location_gets_the_scope_of_the_receiving_interface()
    {
        var network = new FakeNetwork();
        network.Receive("HTTP/1.1 200 OK\r\nLOCATION: http://[fe80::9]:8080/d.xml?a=1\r\nST: upnp:rootdevice\r\n" +
                        "USN: uuid:1::upnp:rootdevice\r\n\r\n", source: "fe80::9%3", via: LinkLocal);
        network.Complete();
        var discovery = new SsdpDiscovery(new FakeInterfaces(LinkLocal), network, null);

        var found = new List<SsdpMessage>();
        await foreach (var m in discovery.SearchAsync("ssdp:all", 1, TestContext.Current.CancellationToken))
            found.Add(m);

        var location = Assert.Single(found).Location;
        Assert.Equal(3, IPAddress.Parse(location.DnsSafeHost).ScopeId);
        Assert.Equal(8080, location.Port);
        Assert.Equal("/d.xml?a=1", location.PathAndQuery);
    }
}
