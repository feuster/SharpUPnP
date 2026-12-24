using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Upnp.WebServer;
using Upnp.Core;
using Upnp.Hosting;

namespace Upnp.Server;

/// <summary>Settings of a registered media server.</summary>
public sealed class UpnpMediaServerOptions
{
    /// <summary>The name control points show.</summary>
    public string FriendlyName { get; set; } = $"{ProductInfo.Name} on {Environment.MachineName}";

    /// <summary>Where the device ID is kept; by default the user's application data.</summary>
    public string? StateDirectory { get; set; }

    /// <summary>The pages of a web interface; null for none. Everyone who reaches the server can use it.</summary>
    public IWebContentProvider? WebPages { get; set; }

    /// <summary>Converts files for the web interface which a browser cannot play; null for none.</summary>
    public FFmpegConverter? Converter { get; set; }

    /// <summary>Pictures of the server, which control points may show.</summary>
    public IReadOnlyList<DeviceIcon> Icons { get; set; } = [];
}

/// <summary>Registration for dependency injection.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Adds a media server over a library that runs with the host.</summary>
    /// <remarks>Call <c>AddUpnpDeviceHost</c> first to set the port.</remarks>
    public static IServiceCollection AddUpnpMediaServer<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TLibrary>(
        this IServiceCollection services,
        Action<UpnpMediaServerOptions>? configure = null)
        where TLibrary : class, IContentLibrary
    {
        var options = new UpnpMediaServerOptions();
        configure?.Invoke(options);
        services.AddUpnpDeviceHost();
        services.TryAddSingleton<TLibrary>();
        services.AddSingleton<IHostedService>(provider => new MediaServerService(
            provider.GetRequiredService<IUpnpDeviceHost>(), provider.GetRequiredService<TLibrary>(), options,
            provider.GetService<ILogger<TLibrary>>()));
        return services;
    }

    private sealed class MediaServerService(IUpnpDeviceHost host, IContentLibrary library,
        UpnpMediaServerOptions options, ILogger? logger) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var udn = DeviceIdentity.LoadOrCreate("mediaserver", options.StateDirectory);
            var device = new MediaServerDevice(library, udn, options.FriendlyName, options.WebPages,
                options.Converter) { Icons = options.Icons };
            // At once when the server is told to stop: a viewer must not hold it up, and no ffmpeg stays behind.
            using var ending = stoppingToken.Register(device.Dispose);
            await using var running = await host.StartAsync(device, stoppingToken).ConfigureAwait(false);
            foreach (var page in running.WebPages)
                logger?.LogInformation("Web page: {Url}", new Uri(page, "/"));
            // The first scan may take long; the server answers meanwhile.
            if (library is IRefreshingLibrary refreshing)
                await refreshing.RunAsync(stoppingToken).ConfigureAwait(false);
            await Task.Delay(Timeout.Infinite, stoppingToken).ConfigureAwait(false);
        }
    }
}
