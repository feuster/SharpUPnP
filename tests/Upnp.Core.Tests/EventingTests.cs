using Xunit;

namespace Upnp.Core.Tests;

public class EventingTests
{
    private static LastChange Read(string sample, string file) => LastChangeSerializer.Read(
        GenaPropertySetSerializer.Read(Samples.Bytes($"{sample}/{file}.xml"))["LastChange"]);

    [Fact]
    public void PropertySet_round_trip()
    {
        var read = GenaPropertySetSerializer.Read(GenaPropertySetSerializer.Write(
            [new("SystemUpdateID", "7"), new("ContainerUpdateIDs", "a & <b>\nc")]));

        Assert.Equal("7", read["SystemUpdateID"]);
        Assert.Equal("a & <b>\nc", read["ContainerUpdateIDs"]);
    }

    [Fact]
    public void Reads_sample_lastchange()
    {
        var transport = Read("digitradio-renderer", "lastchange-propertyset");
        var rendering = Read("digitradio-renderer", "lastchange-rcs-propertyset");

        Assert.Equal(LastChangeKind.AvTransport, transport.Kind);
        Assert.Contains(new LastChangeVariable("TransportState", "NO_MEDIA_PRESENT"), transport.Variables);
        Assert.Equal(LastChangeKind.RenderingControl, rendering.Kind);
        Assert.Contains(new LastChangeVariable("Volume", "53", 0, "Master"), rendering.Variables);
    }

    [Fact]
    public void LastChange_round_trip_keeps_channel()
    {
        var change = new LastChange(LastChangeKind.RenderingControl,
            [new("Volume", "10", 0, "Master"), new("Mute", "0", 1, "LF")]);

        var read = LastChangeSerializer.Read(LastChangeSerializer.Write(change));

        Assert.Equal(change.Kind, read.Kind);
        Assert.Equal(change.Variables, read.Variables);
    }

    [Fact]
    public void LastChange_inside_propertyset_is_identical_after_decoding()
    {
        var text = LastChangeSerializer.Write(new(LastChangeKind.AvTransport,
            [new("AVTransportURIMetaData", "<DIDL-Lite>a & b\r\n</DIDL-Lite>")]));

        var decoded = GenaPropertySetSerializer.Read(
            GenaPropertySetSerializer.Write([new("LastChange", text)]))["LastChange"];

        Assert.Equal(text, decoded);
        Assert.Equal("<DIDL-Lite>a & b\r\n</DIDL-Lite>", LastChangeSerializer.Read(decoded).Variables[0].Value);
    }
}
