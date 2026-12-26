using System.Runtime.CompilerServices;
using Upnp.Controller;
using Upnp.Core;
using Upnp.Ssdp;

namespace Upnp.App.Controller.Gui;

/// <summary>The content of a folder, page by page.</summary>
public delegate IAsyncEnumerable<IReadOnlyList<DidlObject>> Browse(string id, CancellationToken ct);

/// <summary>A media server; it is opened for the renderer that shall fetch from it.</summary>
public sealed record Server(string Name, Func<Renderer?, CancellationToken, Task<Browse>> Open)
{
    public override string ToString() => Name;
}

public sealed record Renderer(string Name, IAVTransportClient Transport, IRenderingControlClient? Rendering,
    RemoteDevice? Device = null)
{
    public override string ToString() => Name;
}

public sealed record Devices(IReadOnlyList<Server> Servers, IReadOnlyList<Renderer> Renderers);

/// <summary>The servers and renderers on the network.</summary>
public sealed class Network(ControlPoint point, ISsdpDiscovery discovery)
{
    /// <summary>A folder id of this form asks for the titles containing what follows; no real id holds a NUL.</summary>
    public const string SearchPrefix = "\0search:";

    private const string MediaServer = "urn:schemas-upnp-org:device:MediaServer:1";
    private const string MediaRenderer = "urn:schemas-upnp-org:device:MediaRenderer:1";
    private const string ContentDirectory = "urn:schemas-upnp-org:service:ContentDirectory:1";
    private const string AvTransport = "urn:schemas-upnp-org:service:AVTransport:1";
    private const string RenderingControl = "urn:schemas-upnp-org:service:RenderingControl:1";

    public async Task<Devices> FindAsync(CancellationToken ct)
    {
        var servers = point.FindAsync(discovery, MediaServer, Report, ct);
        var renderers = point.FindAsync(discovery, MediaRenderer, Report, ct);
        await Task.WhenAll(servers, renderers);
        return new(
            [.. (await servers).Where(d => d.Service(ContentDirectory) is not null)
                .Select(d => new Server(Name(d), (near, token) => OpenAsync(d, near?.Device, token)))],
            [.. (await renderers).Where(d => d.Service(AvTransport) is not null)
                .Select(d => new Renderer(Name(d), new AVTransportClient(d.Service(AvTransport)!),
                    d.Service(RenderingControl) is { } rendering ? new RenderingControlClient(rendering) : null, d))]);
    }

    // The renderer fetches the media itself, so the server's links must be on its network.
    private async Task<Browse> OpenAsync(RemoteDevice server, RemoteDevice? renderer, CancellationToken ct)
    {
        var near = server;
        if (renderer is not null && server.LocationNear(renderer) is var location && location != server.Location)
        {
            try
            {
                near = await point.ConnectAsync(location, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                UpnpDiagnostics.Report(e);
            }
        }
        var content = new ContentDirectoryClient(near.Service(ContentDirectory) ?? server.Service(ContentDirectory)!);
        return (id, token) => id.StartsWith(SearchPrefix, StringComparison.Ordinal)
            ? SearchAsync(content, id[SearchPrefix.Length..], token)
            : content.BrowsePagesAsync(id, token);
    }

    public static string Criteria(string term) =>
        $"dc:title contains \"{term.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"";

    // shortcut: the first 1000 matches only; page on demand if anyone needs more.
    private static async IAsyncEnumerable<IReadOnlyList<DidlObject>> SearchAsync(IContentDirectoryClient content,
        string term, [EnumeratorCancellation] CancellationToken ct)
    {
        var criteria = Criteria(term);
        for (var start = 0; start < 1000;)
        {
            var page = await content.SearchAsync("0", criteria, start, 200, ct);
            if (page.Objects.Count == 0) yield break;
            yield return page.Objects;
            start += page.Objects.Count;
            if (page.TotalMatches > 0 && start >= page.TotalMatches) yield break;
        }
    }

    private static string Name(RemoteDevice device) =>
        MediaPlayer.ViewModels.Text.Clean(device.Description.Device.FriendlyName);

    private static void Report(Uri location, Exception e) => UpnpDiagnostics.Report(e);
}
