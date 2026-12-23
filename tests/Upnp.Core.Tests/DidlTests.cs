using System.Globalization;
using Xunit;

namespace Upnp.Core.Tests;

public class DidlTests
{
    private static string Result(string sample, string file) =>
        SoapSerializer.ReadResponse(Samples.Bytes($"{sample}/{file}.xml")).Arguments[0].Value;

    private static DidlItem Item(string title) => new("1", "0", title, "object.item", []);

    [Fact]
    public void Reads_sample_browse_result()
    {
        var containers = DidlLiteSerializer.Read(Result("fritzbox-mediaserver", "browse-response"));
        var song = Assert.IsType<DidlItem>(Assert.Single(
            DidlLiteSerializer.Read(Result("fritzbox-mediaserver", "browse-items-response"))));

        Assert.Equal(["Musik", "Bilder", "Filme"], containers.Select(c => c.Title));
        Assert.Equal(6, Assert.IsType<DidlContainer>(containers[0]).ChildCount);
        Assert.True(((DidlContainer)containers[0]).Searchable);
        Assert.Equal("Fly FRITZ! Fly", song.Title);
        Assert.Equal("AVM GmbH", song.Artist);
        Assert.Equal(1, song.OriginalTrackNumber);
        var res = Assert.Single(song.Resources);
        Assert.Equal(104464, res.Size);
        Assert.Equal(TimeSpan.Zero, res.Duration);
        Assert.Equal("audio/mpeg", res.ProtocolInfo.ContentFormat);
    }

    [Theory]
    [InlineData("fritzbox-mediaserver", "browse-response")]
    [InlineData("fritzbox-mediaserver", "browse-items-response")]
    [InlineData("minidlna-mediaserver", "browse-response")]
    [InlineData("minidlna-mediaserver", "browse-items-response")]
    public void Round_trip_keeps_everything(string sample, string file)
    {
        var first = DidlLiteSerializer.Read(Result(sample, file));
        var second = DidlLiteSerializer.Read(DidlLiteSerializer.Write(first));

        Assert.NotEmpty(first);
        Assert.Equal(first.Select(o => o.GetType()), second.Select(o => o.GetType()));
        foreach (var (a, b) in first.Zip(second))
            Assert.Equivalent(a, b, strict: true);
        var resources = first.OfType<DidlItem>().SelectMany(i => i.Resources).ToList();
        Assert.Equal(resources, second.OfType<DidlItem>().SelectMany(i => i.Resources));
    }

    [Theory]
    [InlineData("0:03:25", 205_000)]
    [InlineData("25:00:00", 90_000_000)]
    [InlineData("0:00:01.500", 1_500)]
    [InlineData("0:00:01.1/2", 1_500)]
    public void Duration_parses(string text, int milliseconds)
    {
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");

        Assert.True(UpnpDuration.TryParse(text, out var value));
        Assert.Equal(TimeSpan.FromMilliseconds(milliseconds), value);
    }

    [Theory]
    [InlineData("NOT_IMPLEMENTED")]
    [InlineData("")]
    [InlineData("0:99:00")]
    [InlineData("9999999999:00:00")]
    public void Duration_rejects(string text) => Assert.False(UpnpDuration.TryParse(text, out _));

    [Fact]
    public void Duration_formats()
    {
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");

        Assert.Equal("25:00:00", UpnpDuration.Format(TimeSpan.FromHours(25)));
        Assert.Equal("0:00:01.500", UpnpDuration.Format(TimeSpan.FromSeconds(1.5)));
    }

    [Fact]
    public void Control_character_in_title_is_dropped() => Assert.Equal("ab",
        DidlLiteSerializer.Read(DidlLiteSerializer.Write([Item("a\u0001b")]))[0].Title);

    [Fact]
    public void Ampersand_title_survives_didl_inside_soap()
    {
        var response = new SoapResponse("urn:x", "Browse",
            [new("Result", DidlLiteSerializer.Write([Item("A & <B>")]))]);

        var result = SoapSerializer.ReadResponse(SoapSerializer.WriteResponse(response)).Arguments[0].Value;

        Assert.StartsWith("<DIDL-Lite", result);
        Assert.Equal("A & <B>", DidlLiteSerializer.Read(result)[0].Title);
    }

    [Theory]
    [InlineData("<item parentID='0'><title>t</title><class>c</class></item>")]
    [InlineData("<item id='2'><title>t</title><class>c</class></item>")]
    [InlineData("<item id='2' parentID='0'><class>c</class></item>")]
    [InlineData("<container id='2' parentID='0'><title>t</title></container>")]
    public void Broken_object_is_skipped_and_the_rest_is_kept(string broken)
    {
        const string good = "<item id='1' parentID='0'><title>a</title><class>c</class></item>";
        const string other = "<item id='3' parentID='0'><title>b</title><class>c</class></item>";

        var objects = DidlLiteSerializer.Read($"<DIDL-Lite>{good}{broken}{other}</DIDL-Lite>");

        Assert.Equal(["1", "3"], objects.Select(o => o.Id));
    }

    [Fact]
    public void Bad_res_is_skipped()
    {
        var item = (DidlItem)DidlLiteSerializer.Read(
            "<DIDL-Lite><item id='1' parentID='0'><title/><class>object.item</class>" +
            "<res protocolInfo='nonsense'>http://h/a</res><res protocolInfo='a:b:c:d'>/relative</res>" +
            "<res protocolInfo='http-get:*:audio/mpeg:*'>http://h/b</res></item></DIDL-Lite>")[0];

        Assert.Equal("", item.Title);
        Assert.Equal("http://h/b", Assert.Single(item.Resources).Uri.OriginalString);
    }
}
