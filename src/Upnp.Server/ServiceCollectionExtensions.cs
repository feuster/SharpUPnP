using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Upnp.WebServer;
using Upnp.Core;
using Upnp.Hosting;
using Upnp.Ssdp;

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

    /// <summary>Who may add and delete files, over the web interface or FTP; null for nobody. Needs a
    /// <see cref="FolderLibrary"/>.</summary>
    public FileAccessOptions? FileAccess { get; set; }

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
        if (options.FileAccess is { } access && (access.WebUpload || access.Ftp)
            && (access.User.Length == 0 || !PasswordHash.IsValid(access.PasswordHash)))
            throw new ArgumentException("Changing files needs a user name and a password hash.", nameof(configure));
        services.AddSingleton<IHostedService>(provider => new MediaServerService(
            provider.GetRequiredService<IUpnpDeviceHost>(), provider.GetRequiredService<TLibrary>(), options,
            provider.GetRequiredService<INetworkInterfaceProvider>(), provider.GetService<ILogger<TLibrary>>()));
        return services;
    }

    private sealed class MediaServerService(IUpnpDeviceHost host, IContentLibrary library,
        UpnpMediaServerOptions options, INetworkInterfaceProvider interfaces, ILogger? logger) : BackgroundService
    {
        // Without a certificate there is no FTP; the media are served all the same.
        private System.Security.Cryptography.X509Certificates.X509Certificate2? Certificate(ILogger log)
        {
            try
            {
                return FtpCertificate.LoadOrCreate(options.StateDirectory ?? DeviceIdentity.DefaultDirectory, log);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException
                or System.Security.Cryptography.CryptographicException)
            {
                log.LogError(e, "FTP is off: its certificate cannot be made or read");
                return null;
            }
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var udn = DeviceIdentity.LoadOrCreate("mediaserver", options.StateDirectory);
            var log = logger ?? NullLogger.Instance;
            var access = options.FileAccess is { } asked && (asked.WebUpload || asked.Ftp) ? asked : null;
            var folders = library as FolderLibrary;
            if (access is not null && folders is null)
                throw new InvalidOperationException("Only the files of a FolderLibrary can be changed.");
            var store = access is null ? null : new FileStore(folders!.Options.Folders, folders.Refresh, log);
            var guard = access is null ? null : new LoginGuard(access.User, access.PasswordHash, log);
            var web = access is { WebUpload: true } ? new WebFiles(folders!, store!, guard!) : null;
            var device = new MediaServerDevice(library, udn, options.FriendlyName, options.WebPages,
                options.Converter, web) { Icons = options.Icons };
            // At once when the server is told to stop: a viewer must not hold it up, and no ffmpeg stays behind.
            using var ending = stoppingToken.Register(device.Dispose);
            await using var running = await host.StartAsync(device, stoppingToken).ConfigureAwait(false);
            foreach (var page in running.WebPages)
                logger?.LogInformation("Web page: {Url}", new Uri(page, "/"));
            using var certificate = access is { Ftp: true } ? Certificate(log) : null;
            await using var ftp = certificate is null ? null : new FtpServer(store!, guard!, certificate,
                access!.FtpPlain, () => [.. interfaces.GetEligibleInterfaces()
                    .Select(i => new LocalSubnet(i.Address, i.PrefixLength))], log);
            try
            {
                ftp?.Start(access!.FtpPort);
                if (ftp is not null)
                    log.LogInformation("FTP on port {Port}{Plain}; certificate {Thumbprint}", ftp.Port,
                        access!.FtpPlain ? ", also without TLS" : "",
                        certificate!.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256));
            }
            catch (System.Net.Sockets.SocketException e)
            {
                // The media are served all the same.
                log.LogError(e, "FTP cannot listen on port {Port}", access!.FtpPort);
            }
            // The first scan may take long; the server answers meanwhile.
            if (library is IRefreshingLibrary refreshing)
                await refreshing.RunAsync(stoppingToken).ConfigureAwait(false);
            await Task.Delay(Timeout.Infinite, stoppingToken).ConfigureAwait(false);
        }
    }
}
