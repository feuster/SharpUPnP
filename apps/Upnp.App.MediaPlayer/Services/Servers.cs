using Upnp.App.MediaPlayer.ViewModels;
using Upnp.Controller;
using Upnp.Core;
using Upnp.Ssdp;
using System.Net.Http;

namespace Upnp.App.MediaPlayer.Services;

/// <summary>The media servers on the network, for the library.</summary>
public static class Servers
{
    private const string MediaServer = "urn:schemas-upnp-org:device:MediaServer:1";
    private const string ContentDirectory = "urn:schemas-upnp-org:service:ContentDirectory:1";

    public static Func<CancellationToken, Task<IReadOnlyList<LibraryServer>>> Finder(ControlPoint point,
        ISsdpDiscovery discovery) => async ct =>
    {
        var silent = new List<LibraryServer>();
        var found = await point.FindAsync(discovery, MediaServer, (location, e) =>
        {
            UpnpDiagnostics.Report(e);
            // Listed all the same, so that the window says why it is missing.
            silent.Add(new($"{location.Host} (does not answer)",
                (_, _) => Task.FromException<IReadOnlyList<DidlObject>>(new HttpRequestException(e.Message))));
        }, ct);
        return [.. found
            .Select(d => (d.Description.Device.FriendlyName, Service: d.Service(ContentDirectory)))
            .Where(d => d.Service is not null)
            .Select(d => new LibraryServer(d.FriendlyName,
                new ContentDirectoryClient(d.Service!).BrowseAllAsync))
            .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase), .. silent];
    };
}
