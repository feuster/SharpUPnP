using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Upnp.Ssdp;

namespace Upnp.Controller;

/// <summary>Registration for dependency injection.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Adds the control point, the device watcher and the event subscriber.</summary>
    public static IServiceCollection AddUpnpController(this IServiceCollection services,
        ControlPointOptions? options = null)
    {
        services.TryAddSingleton<INetworkInterfaceProvider>(_ => new NetworkInterfaceProvider());
        services.TryAddSingleton<ISsdpDiscovery>(p => new SsdpDiscovery(
            p.GetRequiredService<INetworkInterfaceProvider>(), p.GetService<ILogger<SsdpDiscovery>>()));
        services.TryAddSingleton(_ => new ControlPoint(options));
        services.TryAddSingleton(p => new DeviceWatcher(p.GetRequiredService<ISsdpDiscovery>()));
        services.TryAddSingleton<IEventSubscriber>(p => new EventSubscriber(
            p.GetRequiredService<INetworkInterfaceProvider>(), p.GetService<ILoggerFactory>()));
        return services;
    }
}
