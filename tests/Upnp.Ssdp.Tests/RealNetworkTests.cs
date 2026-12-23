using Xunit;

namespace Upnp.Ssdp.Tests;

// Use the real network, so they only run on request: dotnet test ... -- --explicit only
public class RealNetworkTests
{
    [Fact(Explicit = true)]
    public async Task Search_finds_devices()
    {
        using var interfaces = new NetworkInterfaceProvider();
        var found = new List<SsdpMessage>();
        await foreach (var message in new SsdpDiscovery(interfaces).SearchAsync("upnp:rootdevice", 3,
                           TestContext.Current.CancellationToken))
            found.Add(message);

        foreach (var m in found.OrderBy(m => m.Location.Host))
            TestContext.Current.TestOutputHelper!.WriteLine($"{m.Location}  {m.Server}");
        Assert.NotEmpty(found);
    }
}
