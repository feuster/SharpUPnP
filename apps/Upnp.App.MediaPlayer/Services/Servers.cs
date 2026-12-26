using Upnp.App.MediaPlayer.ViewModels;
using Upnp.Controller;
using Upnp.Core;
using Upnp.Ssdp;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace Upnp.App.MediaPlayer.Services;

/// <summary>The media servers on the network, for the library.</summary>
public static class Servers
{
    private const string MediaServer = "urn:schemas-upnp-org:device:MediaServer:1";
    private const string ContentDirectory = "urn:schemas-upnp-org:service:ContentDirectory:1";

    public static Func<CancellationToken, IAsyncEnumerable<LibraryServer>> Finder(ControlPoint point,
        ISsdpDiscovery discovery) => ct => FindAsync(point, discovery, ct);

    private static async IAsyncEnumerable<LibraryServer> FindAsync(ControlPoint point, ISsdpDiscovery discovery,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var servers = Channel.CreateUnbounded<LibraryServer>();
        var search = SearchAsync();
        await foreach (var server in servers.Reader.ReadAllAsync(ct)) yield return server;
        await search;

        async Task SearchAsync()
        {
            Exception? error = null;
            try
            {
                await foreach (var device in point.FindEachAsync(discovery, MediaServer, Silent, ct))
                    if (device.Service(ContentDirectory) is { } content)
                        servers.Writer.TryWrite(new(device.Description.Device.FriendlyName,
                            new ContentDirectoryClient(content).BrowsePagesAsync));
            }
            catch (Exception e)
            {
                error = e;
            }
            servers.Writer.TryComplete(error);
        }

        void Silent(Uri location, Exception e)
        {
            UpnpDiagnostics.Report(e);
            // Listed all the same, so that the window says why it is missing.
            servers.Writer.TryWrite(new(L.F("{0} (does not answer)", location.Host),
                (_, _) => throw new HttpRequestException(e.Message), Answers: false));
        }
    }
}
