using Upnp.App.MediaPlayer.ViewModels;
using Upnp.Controller;
using Upnp.Core;
using Upnp.Ssdp;

namespace Upnp.App.MediaPlayer.Services;

/// <summary>The media servers on the network, for the library.</summary>
public static class Servers
{
    private const string MediaServer = "urn:schemas-upnp-org:device:MediaServer:1";
    private const string ContentDirectory = "urn:schemas-upnp-org:service:ContentDirectory:1";

    public static Func<CancellationToken, Task<IReadOnlyList<LibraryServer>>> Finder(ControlPoint point,
        ISsdpDiscovery discovery) => async ct =>
    {
        var found = await point.FindAsync(discovery, MediaServer, (_, e) => UpnpDiagnostics.Report(e), ct);
        return [.. found
            .Select(d => (d.Description.Device.FriendlyName, Service: d.Service(ContentDirectory)))
            .Where(d => d.Service is not null)
            .Select(d => new LibraryServer(d.FriendlyName,
                new ContentDirectoryClient(d.Service!).BrowseAllAsync))
            .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)];
    };
}
