using Xunit;

namespace Upnp.Core.Tests;

public class ToleranceTests
{
    [Theory]
    [InlineData("0:00:01.001", 10_010_000)]
    [InlineData("0:00:00.1234567891", 1_234_568)]
    public void Duration_keeps_the_fraction(string text, long ticks)
    {
        Assert.True(UpnpDuration.TryParse(text, out var value));
        Assert.Equal(ticks, value.Ticks);
    }

    private static string Didl(string content) =>
        "<DIDL-Lite xmlns=\"urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/\" " +
        "xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:upnp=\"urn:schemas-upnp-org:metadata-1-0/upnp/\">" +
        $"<item id=\"1\" parentID=\"0\">{content}<upnp:class>object.item</upnp:class></item></DIDL-Lite>";

    [Fact]
    public void A_negative_size_is_no_size()
    {
        var item = (DidlItem)DidlLiteSerializer.Read(Didl(
            "<dc:title>a</dc:title><res protocolInfo=\"http-get:*:audio/mpeg:*\" size=\"-1\">http://h/a</res>")).Single();

        Assert.Null(item.Resources.Single().Size);
    }

    [Theory]
    [InlineData("<title xmlns=\"urn:other\">foreign</title><dc:title>real</dc:title>", "real")]
    [InlineData("<title>bare</title>", "bare")]
    public void The_Dublin_Core_title_wins(string titles, string expected) =>
        Assert.Equal(expected, DidlLiteSerializer.Read(Didl(titles)).Single().Title);

    [Fact]
    public void An_unreadable_config_id_is_none()
    {
        var description = DeviceDescriptionSerializer.Read(Samples.Utf8(
            "<root configId=\"x\"><device><deviceType>urn:schemas-upnp-org:device:Basic:1</deviceType>" +
            "<friendlyName>a</friendlyName><manufacturer>b</manufacturer><modelName>c</modelName>" +
            "<UDN>uuid:1</UDN></device></root>"));

        Assert.Null(description.ConfigId);
    }

    [Fact]
    public void Broken_parts_of_a_service_description_do_not_lose_the_rest()
    {
        var scpd = ScpdSerializer.Read(Samples.Utf8(
            "<scpd><actionList>" +
            "<action><name>Good</name></action>" +
            "<action><name>Bad</name><argumentList><argument><name>x</name><direction>up</direction>" +
            "<relatedStateVariable>a</relatedStateVariable></argument></argumentList></action>" +
            "<action/></actionList><serviceStateTable>" +
            "<stateVariable><name>a</name><dataType>ui2</dataType>" +
            "<allowedValueRange><maximum>5</maximum></allowedValueRange></stateVariable>" +
            "<stateVariable><name>nameOnly</name></stateVariable>" +
            "</serviceStateTable></scpd>"));

        Assert.Equal("Good", Assert.Single(scpd.Actions).Name);
        Assert.Null(Assert.Single(scpd.StateVariables).Range);
    }

    [Theory]
    [InlineData("channel")]
    [InlineData("Channel")]
    public void The_channel_is_read_in_both_spellings(string name)
    {
        var change = LastChangeSerializer.Read(
            $"<Event><InstanceID val=\"0\"><Volume {name}=\"Master\" val=\"5\"/></InstanceID></Event>");

        Assert.Equal("Master", change.Variables.Single().Channel);
    }
}
