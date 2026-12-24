using Xunit;

namespace Upnp.Core.Tests;

public class UpnpTypeTests
{
    private const string Two = "urn:schemas-upnp-org:service:ContentDirectory:2";

    [Theory]
    [InlineData(Two, Two, true)]
    [InlineData(Two, "urn:schemas-upnp-org:service:ContentDirectory:1", true)]
    [InlineData(Two, "urn:schemas-upnp-org:service:ContentDirectory:3", false)]
    [InlineData(Two, "urn:schemas-upnp-org:service:ContentDirectory:0", false)]
    [InlineData(Two, "urn:schemas-upnp-org:service:ConnectionManager:1", false)]
    [InlineData(Two, "urn:schemas-upnp-org:device:ContentDirectory:1", false)]
    [InlineData(Two, "urn:schemas-upnp-org:service:ContentDirectory:x", false)]
    [InlineData("upnp:rootdevice", "upnp:rootdevice", true)]
    [InlineData("uuid:a:2", "uuid:a:1", false)]
    public void A_type_serves_its_own_and_lower_versions(string offered, string asked, bool expected) =>
        Assert.Equal(expected, UpnpTypes.Serves(offered, asked));
}
