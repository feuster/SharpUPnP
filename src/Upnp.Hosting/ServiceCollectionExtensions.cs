using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Upnp.Ssdp;

namespace Upnp.Hosting;

/// <summary>Registration for dependency injection.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Adds <see cref="IUpnpDeviceHost"/> on the interfaces of this machine.</summary>
    public static IServiceCollection AddUpnpDeviceHost(this IServiceCollection services,
        Action<UpnpDeviceHostOptions>? configure = null)
    {
        var options = new UpnpDeviceHostOptions();
        configure?.Invoke(options);
        services.TryAddSingleton<INetworkInterfaceProvider>(_ => new NetworkInterfaceProvider(options.Adapters));
        services.TryAddSingleton<IUpnpDeviceHost>(provider => new UpnpDeviceHost(
            provider.GetRequiredService<INetworkInterfaceProvider>(), options,
            provider.GetService<ILoggerFactory>()));
        return services;
    }
}
