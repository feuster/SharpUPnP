using Upnp.Core;
using Upnp.WebServer;

namespace Upnp.Hosting;

/// <summary>A hosted device that also serves content, below "media/" and "art/" of its URL.</summary>
public interface IUpnpMediaSource : IUpnpDevice
{
    /// <summary>Media files.</summary>
    IMediaResourceProvider? Media { get; }

    /// <summary>Artwork.</summary>
    IMediaResourceProvider? Art { get; }

    /// <summary>Pages for browsers, below "web/"; also served on this machine's own "localhost".</summary>
    IWebContentProvider? Web => null;
}
