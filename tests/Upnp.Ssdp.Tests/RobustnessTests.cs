using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Upnp.Core;
using Xunit;

namespace Upnp.Ssdp.Tests;

public class RobustnessTests
{
    private sealed record Device : IUpnpDevice
    {
        public UniqueDeviceName Udn => new("uuid:root");
        public string DeviceType => "urn:d:Root:1";
        public string FriendlyName => "f";
        public string Manufacturer => "m";
        public string ModelName => "n";
        public IReadOnlyList<IUpnpService> Services => [];
        public IReadOnlyList<IUpnpDevice> EmbeddedDevices => [];
    }

    [Fact]
    public async Task A_change_during_an_update_keeps_the_announced_boot_id()
    {
        var interfaces = new FakeInterfaces(FakeInterfaces.Lan);
        var network = new FakeNetwork();
        var publisher = new SsdpPublisher(interfaces, network, null, (delay, ct) =>
            delay < TimeSpan.FromMinutes(1) ? Task.CompletedTask : Task.Delay(Timeout.Infinite, ct));
        await using var publication = await publisher.PublishAsync(
            new(new Device(), address => new($"http://{address}/d.xml"), 1, "os UPnP/1.1 t/1"),
            TestContext.Current.CancellationToken);
        var before = network.Sent.Count;
        // The new interface goes away again while the update is being sent.
        network.OnSend = sent =>
        {
            if (sent.Datagram.Headers.GetValueOrDefault("NTS") != "ssdp:update") return;
            network.OnSend = null;
            interfaces.Endpoints.Remove(FakeInterfaces.Other);
            interfaces.RaiseChanged();
        };

        interfaces.Endpoints.Add(FakeInterfaces.Other);
        interfaces.RaiseChanged();

        for (var i = 0; i < 200 && !network.Sent.Skip(before).Any(s => s.Datagram.Headers["NTS"] == "ssdp:alive"); i++)
            await Task.Delay(10, TestContext.Current.CancellationToken);
        var after = network.Sent.Skip(before).ToList();
        var next = after.First(s => s.Datagram.Headers["NTS"] == "ssdp:update").Datagram.Headers["NEXTBOOTID.UPNP.ORG"];
        Assert.Equal(next, after.First(s => s.Datagram.Headers["NTS"] == "ssdp:alive").Datagram.Headers["BOOTID.UPNP.ORG"]);
    }

    [Fact]
    public void A_search_for_a_lower_version_is_answered_with_that_version()
    {
        const string two = "urn:schemas-upnp-org:device:MediaServer:2", one = "urn:schemas-upnp-org:device:MediaServer:1";
        var responder = new SearchResponder([(two, new(new("uuid:a"), two))], TimeProvider.System);
        Assert.True(SsdpDatagram.TryParse(System.Text.Encoding.ASCII.GetBytes(
            $"M-SEARCH * HTTP/1.1\r\nMAN: \"ssdp:discover\"\r\nMX: 1\r\nST: {one}\r\n\r\n"), out var search));

        var match = Assert.Single(responder.Answer(search, IPAddress.Parse("192.0.2.1"), true).Matches);

        Assert.Equal((one, $"uuid:a::{one}"), (match.Type, match.Usn.ToString()));
    }

    [Fact]
    public void A_flood_of_sources_does_not_reset_the_limit_of_a_busy_one()
    {
        var responder = new SearchResponder([("upnp:rootdevice", new(new("uuid:a"), "upnp:rootdevice"))],
            TimeProvider.System);
        Assert.True(SsdpDatagram.TryParse(
            "M-SEARCH * HTTP/1.1\r\nMAN: \"ssdp:discover\"\r\nMX: 1\r\nST: upnp:rootdevice\r\n\r\n"u8,
            out var search));
        bool Answered(string source) => responder.Answer(search, IPAddress.Parse(source), true).Matches.Count > 0;
        for (var i = 0; i < 11; i++) Answered("192.0.2.1");

        for (var i = 0; i < 600; i++) Assert.True(Answered($"10.0.{i / 250}.{i % 250 + 1}"));

        Assert.False(Answered("192.0.2.1"));
    }

    [Theory]
    [InlineData("192.0.2.2", false, "192.0.2.2")]
    [InlineData("192.0.2.3", false, "192.0.2.3")]
    [InlineData("192.0.2.4", false, null)]
    [InlineData("239.255.255.250", true, "192.0.2.2")]
    public void A_search_to_either_address_of_a_subnet_arrives(string destination, bool multicast, string? expected)
    {
        LocalEndpointInfo[] endpoints =
            [FakeInterfaces.Lan, new(IPAddress.Parse("192.0.2.3"), 24, 1, "lan")];

        var arrival = UdpChannel.Arrival(endpoints, 1, IPAddress.Parse("192.0.2.9"), IPAddress.Parse(destination));

        Assert.Equal(expected, arrival?.Endpoint.Address.ToString());
        if (arrival is { } found) Assert.Equal(multicast, found.Multicast);
    }

    private sealed class Recorder : ILogger
    {
        public List<LogLevel> Levels { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Levels.Add(logLevel);
    }

    [Fact]
    public void A_socket_that_cannot_be_opened_is_logged()
    {
        var log = new Recorder();

        // Not an address of this machine.
        using var channel = new UdpChannelFactory(2, log).Open([FakeInterfaces.Lan], listen: false);

        Assert.Equal([LogLevel.Warning], log.Levels);
    }
}
