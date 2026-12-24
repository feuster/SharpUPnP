using System.Net;
using System.Net.NetworkInformation;
using Xunit;

namespace Upnp.Ssdp.Tests;

public class InterfaceTests
{
    [Theory]
    [InlineData("192.168.1.5", true)]
    [InlineData("10.0.0.1", true)]
    [InlineData("172.31.0.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("169.254.3.4", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("fe80::1", true)]
    [InlineData("fd12::1", true)]
    [InlineData("2001:db8::1", false)]
    public void Only_private_and_link_local_addresses_are_served(string address, bool eligible) => Assert.Equal(eligible,
        NetworkInterfaceProvider.IsEligible(OperationalStatus.Up, NetworkInterfaceType.Ethernet, true,
            IPAddress.Parse(address)));

    [Theory]
    [InlineData(OperationalStatus.Down, NetworkInterfaceType.Ethernet, true)]
    [InlineData(OperationalStatus.Up, NetworkInterfaceType.Loopback, true)]
    [InlineData(OperationalStatus.Up, NetworkInterfaceType.Ethernet, false)]
    public void Unusable_interfaces_are_skipped(OperationalStatus status, NetworkInterfaceType type, bool multicast) =>
        Assert.False(NetworkInterfaceProvider.IsEligible(status, type, multicast, IPAddress.Parse("192.168.1.5")));

    [Theory]
    [InlineData("192.168.1.5", 24, "192.168.1.200", true)]
    [InlineData("192.168.1.5", 24, "192.168.2.1", false)]
    [InlineData("172.16.0.1", 12, "172.31.255.1", true)]
    [InlineData("fd12::1", 64, "fd12::ffff", true)]
    [InlineData("fd12::1", 64, "fd13::1", false)]
    [InlineData("192.168.1.5", 24, "fd12::1", false)]
    public void Subnet_membership(string local, int prefix, string remote, bool inside) => Assert.Equal(inside,
        new LocalEndpointInfo(IPAddress.Parse(local), prefix, 1, "eth0").Contains(IPAddress.Parse(remote)));
}

public class PrefixTests
{
    [Theory]
    [InlineData("fda5::1", 128, 64)]
    [InlineData("fe80::1", 64, 64)]
    [InlineData("192.168.0.2", 32, 32)]
    public void Single_host_ipv6_prefix_is_widened(string address, int reported, int expected) =>
        Assert.Equal(expected, NetworkInterfaceProvider.Prefix(System.Net.IPAddress.Parse(address), reported));

    [Fact]
    public void Only_the_chosen_adapters_are_used()
    {
        using var provider = new NetworkInterfaceProvider(["00:00:00:00:00:01"]);
        Assert.Empty(provider.GetEligibleInterfaces());
    }

    [Fact]
    public void Adapters_are_named_by_kind_number_and_mac() => Assert.Equal(
        ["LAN 1 (00:11:22:33:44:55)", "WIFI 1 (66:77:88:99:AA:BB)", "LAN 2 (CC:DD:EE:FF:00:11)"],
        NetworkInterfaceProvider.Name([("CC:DD:EE:FF:00:11", false), ("66:77:88:99:AA:BB", true),
            ("00:11:22:33:44:55", false), ("00:11:22:33:44:55", false)]).Select(a => a.Name));

    [Theory]
    [InlineData("LAN 1 (00:11:22:33:44:55)", "00:11:22:33:44:55")]
    [InlineData("00-11-22-aa-bb-cc", "00:11:22:AA:BB:CC")]
    [InlineData("LAN 1", null)]
    [InlineData("00:11:22:33:44:55:66", null)]
    public void The_mac_of_a_setting_selects_the_adapter(string setting, string? mac) =>
        Assert.Equal(mac, NetworkInterfaceProvider.MacOf(setting));
}
