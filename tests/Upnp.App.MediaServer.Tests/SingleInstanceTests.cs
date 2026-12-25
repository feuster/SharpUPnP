using Upnp.App.MediaServer;
using Xunit;

namespace Upnp.App.MediaServer.Tests;

public sealed class SingleInstanceTests
{
    [Fact]
    public void A_second_server_is_refused_until_the_first_has_ended()
    {
        // A name of its own: a server may be running on this computer.
        var name = "SharpUPnP.Test." + Guid.NewGuid().ToString("N");
        var first = SingleInstance.Take(name);
        Assert.NotNull(first);
        Assert.Null(SingleInstance.Take(name));
        first.Dispose();
        using var next = SingleInstance.Take(name);
        Assert.NotNull(next);
    }
}
