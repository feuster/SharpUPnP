using System.Text;
using Xunit;

namespace Upnp.Core.Tests;

public class SoapTests
{
    private const string Avt = "urn:schemas-upnp-org:service:AVTransport:1";

    private static SoapRequest Request(string value) =>
        new(Avt, "Seek", [new("InstanceID", "0"), new("Unit", "REL_TIME"), new("Target", value)]);

    [Fact]
    public void Request_round_trip_keeps_argument_order()
    {
        var read = SoapSerializer.ReadRequest(SoapSerializer.WriteRequest(Request("a\r\nb\nc & <d>")));

        Assert.Equal(Avt, read.ServiceType);
        Assert.Equal("Seek", read.ActionName);
        Assert.Equal(Request("a\r\nb\nc & <d>").Arguments, read.Arguments);
    }

    [Fact]
    public void Written_request_has_soap_1_1_envelope_and_service_namespace()
    {
        var xml = Encoding.UTF8.GetString(SoapSerializer.WriteRequest(Request("x")));

        Assert.StartsWith("<?xml", xml);
        Assert.Contains("http://schemas.xmlsoap.org/soap/envelope/", xml);
        Assert.Contains("encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"", xml);
        Assert.Contains($"<u:Seek xmlns:u=\"{Avt}\">", xml);
        Assert.Contains("<InstanceID>0</InstanceID>", xml);
    }

    [Theory]
    [InlineData("fritzbox-mediaserver")]
    [InlineData("minidlna-mediaserver")]
    public void Reads_sample_browse_response(string sample)
    {
        var response = SoapSerializer.ReadResponse(Samples.Bytes($"{sample}/browse-response.xml"));

        Assert.Equal("Browse", response.ActionName);
        Assert.Equal(["Result", "NumberReturned", "TotalMatches", "UpdateID"], response.Arguments.Select(a => a.Key));
        Assert.StartsWith("<DIDL-Lite", response.Arguments[0].Value);
    }

    [Fact]
    public void Fault_response_throws_with_code()
    {
        var fault = SoapSerializer.WriteFault(new UpnpException(UpnpErrorCode.NoSuchObject, "No such object"));

        var error = Assert.Throws<UpnpException>(() => SoapSerializer.ReadResponse(fault));

        Assert.Equal(701, error.Code.Value);
        Assert.Equal("No such object", error.Message);
    }

    [Fact]
    public void Request_over_64_KiB_throws() => Assert.Throws<UpnpParseException>(() =>
        SoapSerializer.ReadRequest(SoapSerializer.WriteRequest(Request(new string('a', 64 * 1024)))));

    [Fact]
    public void Response_of_100_KiB_is_accepted()
    {
        var response = new SoapResponse(Avt, "GetMediaInfo", [new("CurrentURI", new string('a', 100 * 1024))]);

        Assert.Equal(response.Arguments, SoapSerializer.ReadResponse(SoapSerializer.WriteResponse(response)).Arguments);
    }

    [Fact]
    public void Body_without_action_throws() => Assert.Throws<UpnpParseException>(() =>
        SoapSerializer.ReadRequest(Samples.Utf8("<Envelope><Body/></Envelope>")));
}
