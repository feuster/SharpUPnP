using Xunit;

namespace Upnp.Core.Tests;

public class HostileInputTests
{
    private const string Dtd = """<?xml version="1.0"?><!DOCTYPE x [<!ENTITY a "aaaa">]><x>&a;</x>""";

    // Every parse entry point must be listed here.
    private static readonly Dictionary<string, Action> Parsers = new()
    {
        ["description"] = () => DeviceDescriptionSerializer.Read(Samples.Utf8(Dtd)),
        ["scpd"] = () => ScpdSerializer.Read(Samples.Utf8(Dtd)),
        ["soap request"] = () => SoapSerializer.ReadRequest(Samples.Utf8(Dtd)),
        ["soap response"] = () => SoapSerializer.ReadResponse(Samples.Utf8(Dtd)),
        ["didl"] = () => DidlLiteSerializer.Read(Dtd),
        ["property set"] = () => GenaPropertySetSerializer.Read(Samples.Utf8(Dtd)),
        ["last change"] = () => LastChangeSerializer.Read(Dtd),
    };

    public static TheoryData<string> ParserNames => [.. Parsers.Keys];

    [Theory]
    [MemberData(nameof(ParserNames))]
    public void Dtd_is_rejected(string parser) => Assert.Throws<UpnpParseException>(Parsers[parser]);
}
