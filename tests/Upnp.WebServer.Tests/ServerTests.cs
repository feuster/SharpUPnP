using System.Net;
using System.Net.Sockets;
using System.Text;
using Upnp.Core;
using Xunit;

namespace Upnp.WebServer.Tests;

internal static class Web
{
    public const string Server = "Test/1 UPnP/1.1 SharpUPnP/1";

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<UpnpWebServer> Start(LocalSubnet? subnet = null)
    {
        var server = new UpnpWebServer(new(Server));
        await server.StartAsync([subnet ?? new(IPAddress.Loopback, 8)], Ct);
        return server;
    }

    public static HttpClient Client(UpnpWebServer server) =>
        new() { BaseAddress = server.BaseAddresses[0], Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>Sends text as it is, for requests HttpClient would not produce, and returns the reply.</summary>
    public static async Task<string> Raw(IPAddress address, int port, string request)
    {
        using var tcp = new TcpClient(address.AddressFamily);
        await tcp.ConnectAsync(address, port, Ct);
        await tcp.GetStream().WriteAsync(Encoding.ASCII.GetBytes(request), Ct);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        return await new StreamReader(tcp.GetStream()).ReadToEndAsync(limit.Token);
    }
}

internal sealed class Descriptions : IDescriptionProvider
{
    public bool TryGet(string path, IPAddress localAddress, out ReadOnlyMemory<byte> xml)
    {
        xml = Encoding.UTF8.GetBytes($"<a path=\"{path}\" local=\"{localAddress}\"/>");
        return path is "description.xml" or "scpd/a.xml";
    }
}

public class ServerTests
{
    private static readonly UpnpRoutes Routes = new("/dev", Descriptions: new Descriptions());

    [Fact]
    public async Task Description_is_served()
    {
        await using var server = await Web.Start();
        using var route = server.Map(Routes);
        using var client = Web.Client(server);

        var response = await client.GetAsync("/dev/description.xml", Web.Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/xml; charset=\"utf-8\"", response.Content.Headers.GetValues("Content-Type").Single());
        Assert.Equal(Web.Server, string.Join(' ', response.Headers.GetValues("Server")));
        Assert.Contains("description.xml", await response.Content.ReadAsStringAsync(Web.Ct));
        Assert.Contains("scpd/a.xml", await client.GetStringAsync("/dev/scpd/a.xml", Web.Ct));
    }

    [Fact]
    public async Task Head_returns_headers_only()
    {
        await using var server = await Web.Start();
        using var route = server.Map(Routes);
        using var client = Web.Client(server);

        var response = await client.SendAsync(new(HttpMethod.Head, "/dev/description.xml"), Web.Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Content.Headers.ContentLength > 0);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(Web.Ct));
    }

    [Theory]
    [InlineData("/dev/scpd/missing.xml")]
    [InlineData("/dev/media/1")]
    [InlineData("/other/description.xml")]
    [InlineData("/dev")]
    public async Task Unknown_path_is_404(string path)
    {
        await using var server = await Web.Start();
        using var route = server.Map(Routes);
        using var client = Web.Client(server);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path, Web.Ct)).StatusCode);
    }

    [Fact]
    public async Task Wrong_method_is_405()
    {
        await using var server = await Web.Start();
        using var route = server.Map(Routes);
        using var client = Web.Client(server);

        var response = await client.PostAsync("/dev/description.xml", new StringContent(""), Web.Ct);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.Contains("GET", response.Content.Headers.Allow);
    }

    [Theory]
    [InlineData("evil.example")]
    [InlineData("127.0.0.1:1")]
    [InlineData("10.0.0.1")]
    public async Task Foreign_host_header_is_403(string host)
    {
        await using var server = await Web.Start();
        using var route = server.Map(Routes);
        using var client = Web.Client(server);
        var request = new HttpRequestMessage(HttpMethod.Get, "/dev/description.xml");
        request.Headers.Host = host;

        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(request, Web.Ct)).StatusCode);
    }

    [Fact]
    public async Task Source_outside_the_subnets_is_dropped()
    {
        await using var server = await Web.Start(new(IPAddress.Loopback, 32));
        using var route = server.Map(Routes);
        using var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (context, ct) =>
            {
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                socket.Bind(new IPEndPoint(IPAddress.Parse("127.0.0.2"), 0));
                await socket.ConnectAsync(context.DnsEndPoint, ct);
                return new NetworkStream(socket, ownsSocket: true);
            },
        };
        using var client = new HttpClient(handler) { BaseAddress = server.BaseAddresses[0] };

        // Dropped when it connects, so it cannot take up one of the connections.
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("/dev/description.xml", Web.Ct));
    }

    [Fact]
    public async Task One_source_cannot_use_up_the_connections()
    {
        await using var server = await Web.Start();
        using var route = server.Map(Routes);
        var port = server.BaseAddresses[0].Port;
        var idle = new List<TcpClient>();
        try
        {
            async Task Open(int count)
            {
                for (var i = 0; i < count; i++)
                {
                    idle.Add(new TcpClient());
                    await idle[^1].ConnectAsync(IPAddress.Loopback, port, Web.Ct);
                }
                await Task.Delay(200, Web.Ct);
            }

            // The 64th connection is still served, the 65th is not.
            await Open(63);
            using (var last = Web.Client(server))
                Assert.Equal(HttpStatusCode.OK, (await last.GetAsync("/dev/description.xml", Web.Ct)).StatusCode);
            await Task.Delay(200, Web.Ct);
            await Open(1);
            using var client = Web.Client(server);

            await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("/dev/description.xml", Web.Ct));

            foreach (var tcp in idle) tcp.Dispose();
            await Task.Delay(200, Web.Ct);
            using var again = Web.Client(server);
            Assert.Equal(HttpStatusCode.OK, (await again.GetAsync("/dev/description.xml", Web.Ct)).StatusCode);
        }
        finally
        {
            foreach (var tcp in idle) tcp.Dispose();
        }
    }

    [Fact]
    public async Task Start_after_dispose_is_refused()
    {
        var server = new UpnpWebServer(new(Web.Server));
        await server.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            server.StartAsync([new(IPAddress.Loopback, 8)], Web.Ct));
    }

    [Fact]
    public async Task Dispose_during_start_leaves_nothing_listening()
    {
        for (var i = 0; i < 40; i++)
        {
            var server = new UpnpWebServer(new(Web.Server));
            var start = Task.Run(() => server.StartAsync([new(IPAddress.Loopback, 8)], Web.Ct), Web.Ct);
            if (i % 2 == 0) await Task.Yield();
            await server.DisposeAsync();
            try
            {
                await start;
            }
            catch (ObjectDisposedException)
            {
                continue;
            }
            foreach (var address in server.BaseAddresses)
            {
                using var tcp = new TcpClient();
                await Assert.ThrowsAnyAsync<SocketException>(async () =>
                    await tcp.ConnectAsync(IPAddress.Loopback, address.Port, Web.Ct));
            }
        }
    }

    [Theory]
    [InlineData("[fe80::1]", "fe80::1%7", true)]
    [InlineData("192.168.1.2:80", "192.168.1.2", true)]
    [InlineData("192.168.1.3:80", "192.168.1.2", false)]
    [InlineData("localhost:80", "127.0.0.1", false)]
    [InlineData("", "127.0.0.1", false)]
    public void Host_header_must_name_the_local_address(string host, string local, bool own) =>
        Assert.Equal(own, RequestGuard.IsOwnHost(host, IPAddress.Parse(local), 80));

    [Theory]
    [InlineData("[::1]", "200")]
    [InlineData("[::1%1]", "400")]
    public async Task Ipv6_host_header_is_accepted_without_a_zone(string host, string status)
    {
        await using var server = await Web.Start(new(IPAddress.IPv6Loopback, 128));
        using var route = server.Map(Routes);
        var port = server.BaseAddresses[0].Port;

        var response = await Web.Raw(IPAddress.IPv6Loopback, port,
            $"GET /dev/description.xml HTTP/1.1\r\nHost: {host}:{port}\r\nConnection: close\r\n\r\n");

        Assert.StartsWith("HTTP/1.1 " + status, response);
    }

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("0.0.0.0")]
    [InlineData("2001:db8::1")]
    public async Task Public_address_is_refused(string address)
    {
        await using var server = new UpnpWebServer(new(Web.Server));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            server.StartAsync([new(IPAddress.Parse(address), 24)], Web.Ct));
    }

    [Fact]
    public async Task Duplicate_base_path_throws()
    {
        await using var server = await Web.Start();
        using var route = server.Map(Routes);

        Assert.Throws<InvalidOperationException>(() => server.Map(new("dev/")));
    }

    [Fact]
    public async Task Disposed_route_is_gone()
    {
        await using var server = await Web.Start();
        var route = server.Map(Routes);
        using var client = Web.Client(server);
        route.Dispose();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/dev/description.xml", Web.Ct)).StatusCode);
        using var again = server.Map(Routes);
    }

    [Fact]
    public async Task Base_address_is_found_by_local_address()
    {
        await using var server = await Web.Start();

        Assert.Equal(server.BaseAddresses[0], server.BaseAddressFor(IPAddress.Loopback));
        Assert.Null(server.BaseAddressFor(IPAddress.Parse("10.1.2.3")));
    }

    [Fact]
    public async Task Application_configuration_is_ignored()
    {
        Environment.SetEnvironmentVariable("ASPNETCORE_URLS", "http://127.0.0.1:1");
        try
        {
            await using var server = await Web.Start();

            Assert.NotEqual(1, Assert.Single(server.BaseAddresses).Port);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ASPNETCORE_URLS", null);
        }
    }
}
