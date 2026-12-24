using System.Text;
using Upnp.Core;
using Xunit;

namespace Upnp.Controller.Tests;

public sealed class ConnectTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly StubDevice _device = new();
    private readonly ControlPoint _point = new(new() { Timeout = TimeSpan.FromSeconds(5) });

    public void Dispose()
    {
        _device.Dispose();
        _point.Dispose();
    }

    private void Serve(string description, int status = 200, string soap = "") =>
        _device.Reply = (path, _) => path == "description.xml" ? (200, description) : (status, soap);

    private static string Response(string name, params (string, string)[] values) => Encoding.UTF8.GetString(
        SoapSerializer.WriteResponse(new(StubDevice.Cds, name, [.. values.Select(v => KeyValuePair.Create(v.Item1, v.Item2))])));

    [Fact]
    public async Task Connect_and_invoke()
    {
        Serve(StubDevice.Description(), 200, Response("GetSystemUpdateID", ("Id", "7")));
        var device = await _point.ConnectAsync(_device.Location, Ct);
        Assert.Equal("Stub", device.Description.Device.FriendlyName);
        var result = await device.Service(StubDevice.Cds)!.InvokeAsync("GetSystemUpdateID", [], Ct);
        Assert.Equal("7", result["Id"]);
        var request = _device.Requests.Last();
        Assert.Equal(("POST", "control", $"\"{StubDevice.Cds}#GetSystemUpdateID\""),
            (request.Method, request.Path, request.Action));
    }

    [Fact]
    public async Task Services_of_embedded_devices_and_higher_versions_are_found()
    {
        const string embedded = """
            <deviceList><device><deviceType>urn:x:device:Child:1</deviceType><friendlyName>Child</friendlyName>
            <UDN>uuid:child</UDN><serviceList><service><serviceType>urn:schemas-upnp-org:service:RenderingControl:2</serviceType>
            <serviceId>urn:upnp-org:serviceId:RenderingControl</serviceId><SCPDURL>r.xml</SCPDURL>
            <controlURL>r</controlURL></service></serviceList></device></deviceList>
            """;
        Serve(StubDevice.Description(embedded: embedded));
        var device = await _point.ConnectAsync(_device.Location, Ct);
        var service = device.Service("urn:schemas-upnp-org:service:RenderingControl:1")!;
        Assert.EndsWith(":2", service.ServiceType);
        Assert.Null(service.EventSubUrl);
        Assert.Null(device.Service("urn:schemas-upnp-org:service:ContentDirectory:2"));
        Assert.Null(device.Service("urn:schemas-upnp-org:service:AVTransport:1"));
    }

    // A device names its link-local address without the zone we reach it by.
    [Theory]
    [InlineData("http://[fe80::1]:80/control", "http://[fe80::1%5]:80/control")]
    [InlineData("http://[fe80::2]:80/control", null)]
    [InlineData("http://[fe80::1%6]:80/control", null)]
    [InlineData("http://192.168.0.2/control", null)]
    public void A_link_local_device_may_name_itself_without_the_zone(string named, string? reached)
    {
        var found = ControlPoint.OnDevice(new("http://[fe80::1%5]:80/d.xml"), new(named));
        Assert.Equal(reached is null ? null : new Uri(reached).DnsSafeHost, found?.DnsSafeHost);
    }

    [Theory]
    [InlineData("http://192.168.99.99/control")]
    [InlineData("file:///c:/windows/win.ini")]
    [InlineData("//evil.example/control")]
    [InlineData("ftp://127.0.0.1/control")]
    public async Task Urls_leaving_the_device_are_refused(string control)
    {
        Serve(StubDevice.Description(control));
        await Assert.ThrowsAsync<UpnpParseException>(() => _point.ConnectAsync(_device.Location, Ct));
    }

    [Fact]
    public async Task Only_http_locations_without_redirects()
    {
        await Assert.ThrowsAsync<UpnpParseException>(() => _point.ConnectAsync(new("file:///c:/x.xml"), Ct));
        _device.Reply = (path, _) => path == "description.xml"
            ? (302, new Uri(_device.Base, "other.xml").AbsoluteUri)
            : (200, StubDevice.Description());
        await Assert.ThrowsAsync<HttpRequestException>(() => _point.ConnectAsync(_device.Location, Ct));
        Assert.Single(_device.Requests);
    }

    [Fact]
    public async Task Oversized_and_broken_documents_throw()
    {
        Serve(StubDevice.Description() + new string(' ', 300 * 1024));
        await Assert.ThrowsAsync<UpnpParseException>(() => _point.ConnectAsync(_device.Location, Ct));
        Serve("<html>not a device</html>");
        await Assert.ThrowsAsync<UpnpParseException>(() => _point.ConnectAsync(_device.Location, Ct));
    }

    [Fact]
    public async Task Fault_keeps_its_code_and_other_errors_are_http_errors()
    {
        Serve(StubDevice.Description(), 500,
            Encoding.UTF8.GetString(SoapSerializer.WriteFault(new(new(701), "No such object"))));
        var service = (await _point.ConnectAsync(_device.Location, Ct)).Service(StubDevice.Cds)!;
        var fault = await Assert.ThrowsAsync<UpnpException>(() => service.InvokeAsync("Browse", [], Ct));
        Assert.Equal(701, fault.Code.Value);

        Serve(StubDevice.Description(), 404, "nothing here");
        await Assert.ThrowsAsync<HttpRequestException>(() => service.InvokeAsync("Browse", [], Ct));
    }

    [Fact]
    public async Task A_reply_cut_off_is_an_http_error()
    {
        Serve(StubDevice.Description(), 200, Response("Browse", ("Result", "")));
        var service = (await _point.ConnectAsync(_device.Location, Ct)).Service(StubDevice.Cds)!;
        _device.Truncate = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => service.InvokeAsync("Browse", [], Ct));
        await Assert.ThrowsAsync<HttpRequestException>(() => _point.ConnectAsync(_device.Location, Ct));
    }

    [Fact]
    public async Task Silent_and_vanished_devices_throw()
    {
        Serve(StubDevice.Description());
        var service = (await _point.ConnectAsync(_device.Location, Ct)).Service(StubDevice.Cds)!;
        _device.Reply = (_, _) => null;
        await Assert.ThrowsAsync<TimeoutException>(() => service.InvokeAsync("Browse", [], Ct));
        _device.Dispose();
        await Assert.ThrowsAsync<HttpRequestException>(() => service.InvokeAsync("Browse", [], Ct));
    }
}
