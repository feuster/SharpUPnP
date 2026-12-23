using Xunit;

namespace Upnp.Core.Tests;

public class DeviceDescriptionTests
{
    [Theory]
    [InlineData("digitradio-renderer", "000000000002", "MediaRenderer", 3, "AVTransport/control")]
    [InlineData("audiomaster-renderer", "000000000001", "MediaRenderer", 3, "AVTransport/control")]
    [InlineData("fritzbox-mediaserver", "000000000003", "MediaServer", 4, "/MediaServer/ContentDirectory/Control")]
    [InlineData("minidlna-mediaserver", "000000000004", "MediaServer", 3, "/ctl/ContentDir")]
    public void Reads_each_sample(string sample, string udnEnd, string type, int services, string controlUrl)
    {
        var device = DeviceDescriptionSerializer.Read(Samples.Bytes($"{sample}/description.xml")).Device;

        Assert.Equal($"uuid:00000000-0000-0000-0000-{udnEnd}", device.Udn.Value);
        Assert.Equal($"urn:schemas-upnp-org:device:{type}:1", device.DeviceType);
        Assert.Equal(services, device.Services.Count);
        Assert.Equal(controlUrl, device.Services[0].ControlUrl.OriginalString);
        Assert.NotEmpty(device.Icons);
    }

    [Theory]
    [InlineData("digitradio-renderer")]
    [InlineData("audiomaster-renderer")]
    [InlineData("fritzbox-mediaserver")]
    [InlineData("minidlna-mediaserver")]
    public void Round_trip_keeps_everything(string sample)
    {
        var first = DeviceDescriptionSerializer.Read(Samples.Bytes($"{sample}/description.xml"));
        var second = DeviceDescriptionSerializer.Read(DeviceDescriptionSerializer.Write(first));

        Assert.Equivalent(first, second, strict: true);
    }

    [Fact]
    public void Root_relative_url_stays_relative()
    {
        var description = DeviceDescriptionSerializer.Read(Samples.Bytes("minidlna-mediaserver/description.xml"));
        var url = description.Device.Services[0].ControlUrl;

        Assert.False(url.IsAbsoluteUri);
        Assert.Equal(new Uri("http://192.0.2.10:8200/ctl/ContentDir"),
            description.Resolve(new Uri("http://192.0.2.10:8200/rootDesc.xml"), url));
    }

    [Fact]
    public void Missing_namespace_and_empty_optionals_are_accepted()
    {
        var device = DeviceDescriptionSerializer.Read(Samples.Utf8(
            "<root><device><deviceType> t </deviceType><friendlyName>f</friendlyName><UDN>uuid:1</UDN>" +
            "<manufacturerURL> </manufacturerURL></device></root>")).Device;

        Assert.Equal("t", device.DeviceType);
        Assert.Equal("", device.Manufacturer);
        Assert.Null(device.ManufacturerUrl);
    }

    [Fact]
    public void Missing_udn_throws() => Assert.Throws<UpnpParseException>(() => DeviceDescriptionSerializer.Read(
        Samples.Utf8("<root><device><deviceType>t</deviceType><friendlyName>f</friendlyName></device></root>")));

    [Fact]
    public void Over_size_limit_throws() => Assert.Throws<UpnpParseException>(() =>
        DeviceDescriptionSerializer.Read(Samples.Utf8($"<root>{new string(' ', 512 * 1024)}</root>")));

    [Fact]
    public void Nesting_over_8_throws()
    {
        const string open = "<device><deviceType>t</deviceType><friendlyName>f</friendlyName><UDN>uuid:1</UDN><deviceList>";
        var xml = "<root>" + string.Concat(Enumerable.Repeat(open, 10)) +
                  string.Concat(Enumerable.Repeat("</deviceList></device>", 10)) + "</root>";

        Assert.Throws<UpnpParseException>(() => DeviceDescriptionSerializer.Read(Samples.Utf8(xml)));
    }

    [Fact]
    public void Unique_service_name_round_trips()
    {
        Assert.True(UniqueServiceName.TryParse("uuid:1::upnp:rootdevice", out var name));
        Assert.Equal(new UniqueServiceName(new("uuid:1"), "upnp:rootdevice"), name);
        Assert.Equal("uuid:1::upnp:rootdevice", name.ToString());
        Assert.False(UniqueServiceName.TryParse("nonsense", out _));
    }
}
