using System.Net;
using System.Net.Sockets;
using Upnp.Core;
using Xunit;

namespace Upnp.WebServer.Tests;

public class RobustnessTests
{
    private static readonly LocalSubnet Loopback = new(IPAddress.Loopback, 8);

    private sealed class NoLength : MemoryStream
    {
        public bool Closed { get; private set; }
        public override long Length => throw new IOException("gone");
        protected override void Dispose(bool disposing) => Closed = true;
    }

    private sealed class Provider(Func<CancellationToken, Task<MediaResource?>> get) : IMediaResourceProvider
    {
        public async ValueTask<MediaResource?> GetAsync(string resourceId, CancellationToken ct) => await get(ct);
    }

    [Fact]
    public async Task A_stream_that_cannot_tell_its_length_is_closed()
    {
        await using var server = await Web.Start();
        var stream = new NoLength();
        using var route = server.Map(new("/dev",
            Media: new Provider(_ => Task.FromResult<MediaResource?>(new(stream, "video/mp4")))));
        using var client = Web.Client(server);

        var response = await client.GetAsync("/dev/media/1", Web.Ct);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.True(stream.Closed);
    }

    [Fact]
    public async Task A_server_name_outside_ascii_does_not_break_requests()
    {
        await using var server = new UpnpWebServer(new("Windöws/1 UPnP/1.1 a/1"));
        await server.StartAsync([Loopback], Web.Ct);
        using var route = server.Map(new("/dev", Descriptions: new Descriptions()));
        using var client = Web.Client(server);

        var response = await client.GetAsync("/dev/description.xml", Web.Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Wind?ws/1 UPnP/1.1 a/1", response.Headers.GetValues("Server").Single());
    }

    [Fact]
    public async Task A_start_that_could_not_bind_can_be_tried_again()
    {
        var taken = new TcpListener(IPAddress.Loopback, 0);
        taken.Start();
        var port = ((IPEndPoint)taken.LocalEndpoint).Port;
        await using var server = new UpnpWebServer(new(Web.Server, port));

        await Assert.ThrowsAnyAsync<IOException>(() => server.StartAsync([Loopback], Web.Ct));
        taken.Stop();
        await server.StartAsync([Loopback], Web.Ct);

        Assert.Equal(port, server.BaseAddresses.Single().Port);
    }

    [Fact]
    public async Task Dispose_waits_for_a_handler_that_is_still_running()
    {
        var server = await Web.Start();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = false;
        using var route = server.Map(new("/dev", Media: new Provider(async _ =>
        {
            entered.SetResult();
            // Code from outside that does not look at the token.
            await Task.Delay(TimeSpan.FromSeconds(4), CancellationToken.None);
            finished = true;
            return null;
        })));
        using var client = Web.Client(server);
        var request = client.GetAsync("/dev/media/1", Web.Ct);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), Web.Ct);

        await server.DisposeAsync();

        Assert.True(finished);
        await Record.ExceptionAsync(() => request);
    }
}
