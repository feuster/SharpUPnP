using Xunit;

namespace Upnp.Core.Tests;

public class ReviewFixTests
{
    private static DeviceDescription Device(string body) => DeviceDescriptionSerializer.Read(Samples.Utf8(
        $"<root>{body}<device><deviceType>t</deviceType><friendlyName>f</friendlyName><UDN>uuid:1</UDN>" +
        "<serviceList><service><serviceType>s</serviceType><serviceId>i</serviceId><SCPDURL/></service>" +
        "</serviceList></device></root>"));

    [Fact]
    public void Incomplete_service_is_skipped() => Assert.Empty(Device("").Device.Services);

    [Theory]
    [InlineData("192.0.2.1:80")]
    [InlineData("/")]
    public void Unusable_url_base_falls_back_to_location(string urlBase) => Assert.Equal(
        new Uri("http://192.0.2.10/c"),
        Device($"<URLBase>{urlBase}</URLBase>").Resolve(new Uri("http://192.0.2.10/d.xml"), new Uri("c", UriKind.Relative)));

    [Theory]
    [InlineData("//")]
    [InlineData("//[x")]
    [InlineData("//h:99999/")]
    public void Unresolvable_url_is_a_parse_error(string url) => Assert.Throws<UpnpParseException>(() =>
        Device("").Resolve(new Uri("http://192.0.2.10/d.xml"), new Uri(url, UriKind.Relative)));

    [Fact]
    public void Control_character_in_event_url_is_dropped()
    {
        var description = new DeviceDescription(new(new("uuid:1"), "t", "f", "", "", [],
            [new("s", "i", new("a", UriKind.Relative), new("b", UriKind.Relative), new("/c\u0001", UriKind.Relative))], []));

        var read = DeviceDescriptionSerializer.Read(DeviceDescriptionSerializer.Write(description));

        Assert.Equal("/c", read.Device.Services[0].EventSubUrl!.OriginalString);
    }

    [Fact]
    public void Unescaped_markup_in_values_is_kept()
    {
        var response = SoapSerializer.ReadResponse(Samples.Utf8(
            "<Envelope><Body><BrowseResponse><Result><DIDL-Lite><item id='1' parentID='0'><title>t</title>" +
            "<class>object.item</class></item></DIDL-Lite></Result></BrowseResponse></Body></Envelope>"));
        var properties = GenaPropertySetSerializer.Read(Samples.Utf8(
            "<propertyset><property><LastChange><Event><InstanceID val='0'><Volume val='5'/></InstanceID></Event>" +
            "</LastChange></property></propertyset>"));

        Assert.Equal("t", DidlLiteSerializer.Read(response.Arguments[0].Value)[0].Title);
        Assert.Equal("5", LastChangeSerializer.Read(properties["LastChange"]).Variables[0].Value);
    }
}
