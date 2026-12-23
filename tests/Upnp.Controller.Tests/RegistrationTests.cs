using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Upnp.Controller.Tests;

public class RegistrationTests
{
    [Fact]
    public async Task Everything_the_controller_offers_can_be_resolved()
    {
        await using var services = new ServiceCollection().AddUpnpController().BuildServiceProvider();
        Assert.NotNull(services.GetRequiredService<ControlPoint>());
        Assert.NotNull(services.GetRequiredService<DeviceWatcher>());
        Assert.IsType<EventSubscriber>(services.GetRequiredService<IEventSubscriber>());
    }
}
