using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Upnp.Core;
using Upnp.Ssdp;

namespace Upnp.Hosting;

/// <summary>Settings of a device host.</summary>
public sealed class UpnpDeviceHostOptions
{
    /// <summary>SERVER header, "OS/version UPnP/1.1 product/version".</summary>
    public string Server { get; set; } = DefaultServer();

    /// <summary>HTTP port on every address; 0 picks a free one for each.</summary>
    public int Port { get; set; }

    /// <summary>TTL of SSDP multicast datagrams.</summary>
    public int Ttl { get; set; } = 2;

    private static string DefaultServer() => string.Create(CultureInfo.InvariantCulture,
        $"{(OperatingSystem.IsWindows() ? "Windows" : "Linux")}/{Environment.OSVersion.Version.ToString(2)} UPnP/1.1 " +
        $"{ProductInfo.Name}/{typeof(ProductInfo).Assembly.GetName().Version?.ToString(3)}");
}

/// <summary>Puts devices on the network.</summary>
public interface IUpnpDeviceHost
{
    /// <summary>Serves and announces the device until the result is disposed.</summary>
    /// <param name="device">The root device; its tree must not change while it is hosted.</param>
    /// <param name="ct">Cancels the start.</param>
    Task<IAsyncDisposable> StartAsync(IUpnpDevice device, CancellationToken ct);
}

/// <inheritdoc/>
public sealed class UpnpDeviceHost : IUpnpDeviceHost
{
    private readonly INetworkInterfaceProvider _interfaces;
    private readonly UpnpDeviceHostOptions _options;
    private readonly ILoggerFactory _logging;
    private readonly Func<INetworkInterfaceProvider, ISsdpPublisher> _publisher;

    /// <summary>Hosts devices on the addresses of a provider.</summary>
    public UpnpDeviceHost(INetworkInterfaceProvider interfaces, UpnpDeviceHostOptions? options = null,
        ILoggerFactory? logging = null)
    {
        _interfaces = interfaces;
        _options = options ?? new();
        _logging = logging ?? NullLoggerFactory.Instance;
        _publisher = list => new SsdpPublisher(list, _logging.CreateLogger<SsdpPublisher>(),
            new() { Ttl = _options.Ttl });
    }

    internal UpnpDeviceHost(INetworkInterfaceProvider interfaces, UpnpDeviceHostOptions? options,
        ILoggerFactory? logging, Func<INetworkInterfaceProvider, ISsdpPublisher> publisher)
        : this(interfaces, options, logging) => _publisher = publisher;

    /// <inheritdoc/>
    public async Task<IAsyncDisposable> StartAsync(IUpnpDevice device, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var hosted = new HostedDevice(device, _interfaces, _options, _logging);
        try
        {
            await hosted.StartAsync(_publisher, ct).ConfigureAwait(false);
        }
        catch
        {
            await hosted.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        return hosted;
    }
}
