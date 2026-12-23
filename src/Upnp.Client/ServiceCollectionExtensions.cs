using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Upnp.Core;
using Upnp.Hosting;

namespace Upnp.Client;

/// <summary>Settings of the media renderer.</summary>
public sealed class UpnpMediaRendererOptions
{
    /// <summary>Name shown by controllers.</summary>
    public string FriendlyName { get; set; } = $"{ProductInfo.Name} on {Environment.MachineName}";

    /// <summary>Where the device's identity is kept; the application data folder when null.</summary>
    public string? StateDirectory { get; set; }
}

/// <summary>Registration for dependency injection.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Announces a media renderer that plays through <typeparamref name="TBackend"/>. A local user interface drives
    /// it through <see cref="IMediaRendererControl"/>. The backend must bear being disposed twice.
    /// </summary>
    public static IServiceCollection AddUpnpMediaRenderer<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TBackend>(
        this IServiceCollection services,
        Action<UpnpMediaRendererOptions>? configure = null)
        where TBackend : class, IMediaPlaybackBackend
    {
        var options = new UpnpMediaRendererOptions();
        configure?.Invoke(options);
        services.AddUpnpDeviceHost();
        services.TryAddSingleton<TBackend>();
        services.TryAddSingleton<IMediaRendererControl>(provider =>
            new MediaRendererControl(provider.GetRequiredService<TBackend>()));
        services.AddSingleton<IHostedService>(provider => new MediaRendererService(
            provider.GetRequiredService<IUpnpDeviceHost>(), provider.GetRequiredService<IMediaRendererControl>(),
            provider.GetRequiredService<TBackend>(), options));
        return services;
    }

    private sealed class MediaRendererService(IUpnpDeviceHost host, IMediaRendererControl control,
        IMediaPlaybackBackend backend, UpnpMediaRendererOptions options) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var udn = DeviceIdentity.LoadOrCreate("mediarenderer", options.StateDirectory);
            using var device = new MediaRendererDevice(control, backend.SupportedProtocols, udn,
                options.FriendlyName);
            await using var running = await host.StartAsync(device, stoppingToken).ConfigureAwait(false);
            await Task.Delay(Timeout.Infinite, stoppingToken).ConfigureAwait(false);
        }
    }
}
