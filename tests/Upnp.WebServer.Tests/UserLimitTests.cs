using System.Net;
using Microsoft.AspNetCore.Http;
using Upnp.WebServer;
using Xunit;

namespace Upnp.WebServer.Tests;

public sealed class UserLimitTests
{
    private static readonly IPAddress First = IPAddress.Parse("192.168.1.2");
    private static readonly IPAddress Second = IPAddress.Parse("192.168.1.3");

    [Fact]
    public void A_place_is_held_while_a_request_runs_and_two_minutes_after()
    {
        var clock = new Clock();
        var limit = new UserLimit(1, clock);

        var running = limit.Enter(First);
        clock.Minutes += 10;
        Assert.NotNull(running);
        Assert.Null(limit.Enter(Second));
        // The same device may ask again meanwhile.
        limit.Enter(First)!.Dispose();

        running.Dispose();
        running.Dispose();
        clock.Minutes += 1;
        Assert.Null(limit.Enter(Second));
        clock.Minutes += 1;
        Assert.NotNull(limit.Enter(Second));
    }

    [Theory]
    [InlineData("192.168.1.2", "/id/media/1.mp4", true)]
    [InlineData("192.168.1.2", "/id/web/api/browse", true)]
    [InlineData("192.168.1.2", "/id/web/app.js", false)]
    [InlineData("192.168.1.2", "/id/web/api/status", false)]
    [InlineData("192.168.1.2", "/id/web/api/song", false)]
    [InlineData("192.168.1.2", "/id/description.xml", false)]
    [InlineData("192.168.1.2", "/id/control/cds", false)]
    [InlineData("192.168.1.9", "/id/media/1.mp4", false)]
    [InlineData("127.0.0.1", "/id/web/api/previews", false)]
    public void Only_media_and_the_pages_calls_of_other_computers_count(string remote, string path, bool counted)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(remote);
        context.Request.Path = path;

        Assert.Equal(counted, UpnpWebServer.Counts(context, IPAddress.Parse("192.168.1.9")));
    }

    private sealed class Clock : TimeProvider
    {
        public long Minutes;

        public override long TimestampFrequency => 1;

        public override long GetTimestamp() => Minutes * 60;
    }
}
