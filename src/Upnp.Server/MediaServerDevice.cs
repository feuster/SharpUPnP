using Upnp.Core;
using Upnp.Hosting;
using Upnp.WebServer;

namespace Upnp.Server;

/// <summary>A MediaServer:1 with ContentDirectory:1 and ConnectionManager:1.</summary>
public sealed class MediaServerDevice : IUpnpMediaSource
{
    /// <summary>A media server over a library.</summary>
    public MediaServerDevice(IContentLibrary library, UniqueDeviceName udn, string friendlyName)
        : this(library, udn, friendlyName, TimeSpan.FromSeconds(2))
    {
    }

    /// <summary>A media server that browsers can use, too: the pages come from <paramref name="pages"/>, which
    /// get the library's content from "api/browse". Everyone who reaches the server reaches them.</summary>
    public MediaServerDevice(IContentLibrary library, UniqueDeviceName udn, string friendlyName,
        IWebContentProvider? pages)
        : this(library, udn, friendlyName)
    {
        if (pages is not null) Web = new WebLibrary(library, pages);
    }

    internal MediaServerDevice(IContentLibrary library, UniqueDeviceName udn, string friendlyName,
        TimeSpan moderation)
    {
        Udn = udn;
        FriendlyName = friendlyName;
        Services = [new ContentDirectory(library, moderation), new ConnectionManager(library)];
        Media = new Provider(library.OpenMediaAsync);
        Art = new Provider(library.OpenArtAsync);
    }

    /// <inheritdoc/>
    public UniqueDeviceName Udn { get; }
    /// <inheritdoc/>
    public string DeviceType => "urn:schemas-upnp-org:device:MediaServer:1";
    /// <inheritdoc/>
    public string FriendlyName { get; }
    /// <inheritdoc/>
    public string Manufacturer => ProductInfo.Name;
    /// <inheritdoc/>
    public string ModelName => $"{ProductInfo.Name} Media Server";
    /// <inheritdoc/>
    public IReadOnlyList<IUpnpService> Services { get; }
    /// <inheritdoc/>
    public IReadOnlyList<IUpnpDevice> EmbeddedDevices => [];
    /// <inheritdoc/>
    public IMediaResourceProvider? Media { get; }
    /// <inheritdoc/>
    public IMediaResourceProvider? Art { get; }
    /// <inheritdoc/>
    public IWebContentProvider? Web { get; }

    private sealed class Provider(Func<string, CancellationToken, ValueTask<MediaResource?>> open)
        : IMediaResourceProvider
    {
        public ValueTask<MediaResource?> GetAsync(string resourceId, CancellationToken ct) => open(resourceId, ct);
    }
}
