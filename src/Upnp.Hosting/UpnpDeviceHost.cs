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

    /// <summary>HTTP port on every address; 0 picks a free one for each. A fixed port serves one device at a
    /// time.</summary>
    public int Port { get; set; }

    /// <summary>A port of its own for the device's web pages; null to serve them on <see cref="Port"/>.</summary>
    public int? WebPort { get; set; }

    /// <summary>How many devices are served media and pages at once; 0 for no limit.</summary>
    public int MaxUsers { get; set; }

    /// <summary>Announces a device with web pages a second time, as a plain device that leads to them: Windows
    /// opens its page on a double-click, where it plays from a media server.</summary>
    public bool WebPageEntry { get; set; }

    /// <summary>TTL of SSDP multicast datagrams.</summary>
    public int Ttl { get; set; } = 2;

    /// <summary>The only network adapters to serve, as <c>NetworkAdapter</c> names or MAC addresses; empty for all.
    /// Used by <c>AddUpnpDeviceHost</c>.</summary>
    public IList<string> Adapters { get; } = [];

    /// <summary>Further host names the web servers answer to, beside the computer's own.</summary>
    public IList<string> AllowedNames { get; } = [];

    private static string DefaultServer() => string.Create(CultureInfo.InvariantCulture,
        $"{(OperatingSystem.IsWindows() ? "Windows" : "Linux")}/{Environment.OSVersion.Version.ToString(2)} UPnP/1.1 " +
        $"{ProductInfo.Name}/{typeof(ProductInfo).Assembly.GetName().Version?.ToString(3)}");
}

/// <summary>A device on the network; dispose to take it off.</summary>
public interface IHostedUpnpDevice : IAsyncDisposable
{
    /// <summary>The description's address on every interface served now.</summary>
    IReadOnlyList<Uri> Locations { get; }

    /// <summary>Where a browser finds the device's pages; empty when it has none.</summary>
    IReadOnlyList<Uri> WebPages => [];

    /// <summary>The addresses of those who are subscribed to events.</summary>
    IReadOnlyList<System.Net.IPAddress> Subscribers { get; }

    /// <summary>Raised on a pool thread when the locations or subscribers change.</summary>
    event EventHandler? Changed;
}

/// <summary>Puts devices on the network.</summary>
public interface IUpnpDeviceHost
{
    /// <summary>Serves and announces the device until the result is disposed.</summary>
    /// <param name="device">The root device; its tree must not change while it is hosted.</param>
    /// <param name="ct">Cancels the start.</param>
    /// <exception cref="InvalidOperationException">The fixed port already serves a device.</exception>
    Task<IHostedUpnpDevice> StartAsync(IUpnpDevice device, CancellationToken ct);
}

/// <inheritdoc/>
public sealed class UpnpDeviceHost : IUpnpDeviceHost
{
    private readonly INetworkInterfaceProvider _interfaces;
    private readonly UpnpDeviceHostOptions _options;
    private readonly ILoggerFactory _logging;
    private int _portTaken;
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
    public async Task<IHostedUpnpDevice> StartAsync(IUpnpDevice device, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var fixedPort = _options.Port != 0;
        if (fixedPort && Interlocked.Exchange(ref _portTaken, 1) != 0)
            throw new InvalidOperationException($"Port {_options.Port} already serves a device; use port 0.");
        HostedDevice? hosted = null;
        try
        {
            hosted = new HostedDevice(device, _interfaces, _options, _logging,
                fixedPort ? () => Volatile.Write(ref _portTaken, 0) : null);
            await hosted.StartAsync(_publisher, ct).ConfigureAwait(false);
        }
        catch
        {
            if (hosted is not null) await hosted.DisposeAsync().ConfigureAwait(false);
            else if (fixedPort) Volatile.Write(ref _portTaken, 0);
            throw;
        }
        return hosted;
    }
}
