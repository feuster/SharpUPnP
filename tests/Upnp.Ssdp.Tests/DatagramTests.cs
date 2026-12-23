using System.Text;
using Xunit;

namespace Upnp.Ssdp.Tests;

public class DatagramTests
{
    private static SsdpDatagram Parse(string text)
    {
        Assert.True(SsdpDatagram.TryParse(Encoding.ASCII.GetBytes(text), out var datagram));
        return datagram!;
    }

    [Theory]
    [InlineData("alive-minidlna", "Notify", "NTS", "ssdp:alive")]
    [InlineData("response-minidlna", "Response", "LOCATION", "http://192.0.2.10:8200/rootDesc.xml")]
    [InlineData("response-fritzbox", "Response", "ST", "upnp:rootdevice")]
    [InlineData("response-repeater", "Response", "CACHE-CONTROL", "max-age=1800")]
    [InlineData("search", "Search", "MX", "2")]
    public void Parses_sample_and_round_trips(string sample, string kind, string header, string value)
    {
        var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Samples", $"{sample}.txt"));

        Assert.True(SsdpDatagram.TryParse(bytes, out var first));
        Assert.True(SsdpDatagram.TryParse(first!.ToBytes(), out var second));

        Assert.Equal(kind, first.Kind.ToString());
        Assert.Equal(value, first.Headers[header]);
        Assert.Equal(first.Kind, second!.Kind);
        Assert.Equal(first.Headers.OrderBy(h => h.Key), second.Headers.OrderBy(h => h.Key));
    }

    [Fact]
    public void Lf_only_and_any_header_casing_are_accepted()
    {
        var datagram = Parse("NOTIFY * HTTP/1.1\nhost:239.255.255.250:1900\nnts:  ssdp:byebye \nnonsense\n\n");

        Assert.Equal("ssdp:byebye", datagram.Headers["NTS"]);
        Assert.Equal("239.255.255.250:1900", datagram.Headers["Host"]);
        Assert.Equal(2, datagram.Headers.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("GET / HTTP/1.1\r\n\r\n")]
    [InlineData("HTTP/1.1 404 Not Found\r\n\r\n")]
    [InlineData("\0\0\0\0")]
    public void Unknown_start_line_is_rejected(string text) =>
        Assert.False(SsdpDatagram.TryParse(Encoding.ASCII.GetBytes(text), out _));

    [Fact]
    public void Oversized_datagram_is_rejected() => Assert.False(SsdpDatagram.TryParse(
        Encoding.ASCII.GetBytes("NOTIFY * HTTP/1.1\r\nX: " + new string('a', 8 * 1024)), out _));

    [Theory]
    [InlineData("SERVER", "a\r\nEVIL: 1")]
    [InlineData("SERVER", "a\nb")]
    [InlineData("A\r\nB", "x")]
    [InlineData("A:B", "x")]
    public void Line_breaks_cannot_be_injected(string name, string value)
    {
        var datagram = new SsdpDatagram(SsdpKind.Notify, new Dictionary<string, string> { [name] = value });

        Assert.Throws<ArgumentException>(() => datagram.ToBytes());
    }
}
