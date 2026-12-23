using Xunit;

namespace Upnp.Core.Tests;

public class HostileInputTests
{
    private const string Dtd = """<?xml version="1.0"?><!DOCTYPE x [<!ENTITY a "aaaa">]><x>&a;</x>""";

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
