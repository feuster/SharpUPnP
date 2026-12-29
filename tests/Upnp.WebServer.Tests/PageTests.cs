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
        var policy = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("default-src 'self'", policy);
        // What hls.js needs for the channels: it fetches them itself, feeds the video from a blob and runs a worker.
        Assert.Contains("connect-src 'self' http: https:;", policy);
        Assert.Contains("media-src 'self' blob: http: https:;", policy);
        Assert.Contains("worker-src 'self' blob:;", policy);
        Assert.Contains("img-src 'self' http: https:;", policy);
        Assert.DoesNotContain("script-src", policy);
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

    [Theory]
    [InlineData("brix:80", true)]
    [InlineData("BRIX", true)]
    [InlineData("brix.", true)]
    [InlineData("brix.fritz.box:80", true)]
    [InlineData("brix.local", true)]
    [InlineData("brix:81", false)]
    [InlineData("other", false)]
    [InlineData("brix.evil.example", false)]
    [InlineData("brix.fritz.box.evil.example", false)]
    public void The_computer_is_reached_by_its_own_names_only(string host, bool own)
    {
        var names = RequestGuard.Names(["Brix"], ["local", "fritz.box", ""]);
        Assert.Equal(own, RequestGuard.IsOwnHost(host, IPAddress.Parse("192.168.0.5"), 80, names));
    }

    [Fact]
    public void The_name_localhost_is_refused_on_a_network_address()
    {
        Assert.False(RequestGuard.IsOwnHost("localhost:80", IPAddress.Parse("192.168.0.5"), 80));
        Assert.True(RequestGuard.IsOwnHost("localhost:80", IPAddress.IPv6Loopback, 80));
    }
}

public class StreamedPageTests
{
    private sealed class Streamed(Stream? stream) : IWebContentProvider
    {
        public int Opened { get; private set; }

        public ValueTask<WebContent?> GetAsync(string path, IReadOnlyDictionary<string, string> query,
            CancellationToken ct) => ValueTask.FromResult<WebContent?>(new(default, "video/mp4")
            {
                Open = _ =>
                {
                    Opened++;
                    return ValueTask.FromResult(stream);
                },
            });
    }

    [Fact]
    public async Task Content_made_on_the_way_is_sent_and_only_for_get()
    {
        await using var server = await Web.Start();
        var pages = new Streamed(new MemoryStream("made"u8.ToArray()));
        using var route = server.Map(new("/dev", Web: pages));
        using var client = Web.Client(server);

        using var head = await client.SendAsync(new(HttpMethod.Head, "/dev/web/s"), Web.Ct);
        Assert.Equal(0, pages.Opened);
        Assert.Equal("made", await client.GetStringAsync("/dev/web/s", Web.Ct));
    }

    [Fact]
    public async Task No_stream_means_too_busy()
    {
        await using var server = await Web.Start();
        using var route = server.Map(new("/dev", Web: new Streamed(null)));
        using var client = Web.Client(server);

        using var response = await client.GetAsync("/dev/web/s", Web.Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }
}
