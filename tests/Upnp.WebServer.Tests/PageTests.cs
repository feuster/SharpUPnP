using System.Net;
using System.Text;
using Xunit;

namespace Upnp.WebServer.Tests;

internal sealed class Pages : IWebContentProvider
{
    public ValueTask<WebContent?> GetAsync(string path, IReadOnlyDictionary<string, string> query,
        CancellationToken ct) => ValueTask.FromResult(path is "" or "a"
            ? new WebContent(Encoding.UTF8.GetBytes($"page {path} {query.GetValueOrDefault("id")}"), "text/html")
            : null);
}

public class PageTests
{
    private static readonly UpnpRoutes Routes = new("/dev", Web: new Pages());

    [Fact]
    public async Task The_address_alone_leads_to_the_page()
    {
        await using var server = await Web.Start();
        using var route = server.Map(Routes);
        using var client = Web.Client(server);

        var response = await client.GetAsync("/", Web.Ct);

        Assert.Equal("page  ", await response.Content.ReadAsStringAsync(Web.Ct));
        Assert.Equal("/dev/web/", response.RequestMessage!.RequestUri!.AbsolutePath);
        Assert.Contains("default-src 'self'", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("page a 7", await client.GetStringAsync("/dev/web/a?id=7", Web.Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/dev/web/nope", Web.Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed,
            (await client.PostAsync("/dev/web/a", null, Web.Ct)).StatusCode);
    }

    [Theory]
    [InlineData("localhost", 200)]
    [InlineData("LocalHost", 200)]
    [InlineData("localhost.example", 403)]
    public async Task The_name_localhost_is_accepted_on_loopback(string name, int status)
    {
        await using var server = await Web.Start();
        using var route = server.Map(Routes);
        var port = server.BaseAddresses[0].Port;

        var reply = await Web.Raw(IPAddress.Loopback, port,
            $"GET /dev/web/ HTTP/1.1\r\nHost: {name}:{port}\r\nConnection: close\r\n\r\n");

        Assert.StartsWith($"HTTP/1.1 {status} ", reply);
    }

    [Fact]
    public void The_name_localhost_is_refused_on_a_network_address()
    {
        Assert.False(RequestGuard.IsOwnHost("localhost:80", IPAddress.Parse("192.168.0.5"), 80));
        Assert.True(RequestGuard.IsOwnHost("localhost:80", IPAddress.IPv6Loopback, 80));
    }
}
