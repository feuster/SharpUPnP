using Xunit;

namespace Upnp.Core.Tests;

public class HostileInputTests
{
    private const string Dtd = """<?xml version="1.0"?><!DOCTYPE x [<!ENTITY a "aaaa">]><x>&a;</x>""";

    // 60 KB that used to cost a gigabyte: every child looked through all namespaces of its ancestors again.
    [Fact]
    public void Markup_in_a_value_is_read_without_repeating_the_namespaces()
    {
        var xml = System.Text.Encoding.UTF8.GetBytes(
            "<e:propertyset xmlns:e=\"urn:schemas-upnp-org:event-1-0\""
            + string.Concat(Enumerable.Range(0, 2000).Select(i => $" xmlns:a{i}=\"u{i}\""))
            + "><e:property><v>" + string.Concat(Enumerable.Repeat("<a/>", 3000)) + "</v></e:property></e:propertyset>");
        var before = GC.GetAllocatedBytesForCurrentThread();

        var value = GenaPropertySetSerializer.Read(xml)["v"];

        Assert.StartsWith("<a />", value);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 50_000_000);
    }

    // Every parse entry point must be listed here.
    private static readonly Dictionary<string, Action<string>> Parsers = new()
    {
        ["description"] = xml => DeviceDescriptionSerializer.Read(Samples.Utf8(xml)),
        ["scpd"] = xml => ScpdSerializer.Read(Samples.Utf8(xml)),
        ["soap request"] = xml => SoapSerializer.ReadRequest(Samples.Utf8(xml)),
        ["soap response"] = xml => SoapSerializer.ReadResponse(Samples.Utf8(xml)),
        ["didl"] = xml => DidlLiteSerializer.Read(xml),
        ["property set"] = xml => GenaPropertySetSerializer.Read(Samples.Utf8(xml)),
        ["last change"] = xml => LastChangeSerializer.Read(xml),
    };

    public static TheoryData<string> ParserNames => [.. Parsers.Keys];

    [Theory]
    [MemberData(nameof(ParserNames))]
    public void Dtd_is_rejected(string parser) => Assert.Throws<UpnpParseException>(() => Parsers[parser](Dtd));

    // Unbounded depth overflows the stack and takes the process down.
    [Theory]
    [MemberData(nameof(ParserNames))]
    public void Deep_nesting_is_rejected(string parser)
    {
        var open = string.Concat(Enumerable.Repeat("<a>", 100));
        var closed = open + string.Concat(Enumerable.Repeat("</a>", 100));

        foreach (var xml in new[] { open, closed })
            Assert.Contains("deeper", Assert.Throws<UpnpParseException>(() => Parsers[parser](xml)).Message);
    }
}
