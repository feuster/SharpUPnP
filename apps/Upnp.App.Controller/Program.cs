using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;
using Upnp.Controller;
using Upnp.Core;
using Upnp.Ssdp;

// To the error stream: what "discover" prints is read by scripts.
Console.Error.WriteLine(Banner.Line("Controller"));

const string MediaServer = "urn:schemas-upnp-org:device:MediaServer:1";
const string MediaRenderer = "urn:schemas-upnp-org:device:MediaRenderer:1";
const string ContentDirectory = "urn:schemas-upnp-org:service:ContentDirectory:1";
const string AvTransport = "urn:schemas-upnp-org:service:AVTransport:1";
const string RenderingControl = "urn:schemas-upnp-org:service:RenderingControl:1";

await using var services = new ServiceCollection().AddUpnpController().BuildServiceProvider();
var point = services.GetRequiredService<ControlPoint>();
var discovery = services.GetRequiredService<ISsdpDiscovery>();
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
var ct = stop.Token;

try
{
    switch (args)
    {
        case ["discover"]:
            AnnounceSearch();
            var players = await FindAsync(MediaRenderer);
            // A server is listed with the address the renderers can reach.
            foreach (var device in await FindAsync(MediaServer))
                Console.WriteLine($"server   {Name(device)}  "
                    + $"{(players.Count > 0 ? device.LocationNear(players[0]) : device.Location)}");
            foreach (var device in players) Console.WriteLine($"renderer {Name(device)}  {device.Location}");
            break;
        case ["browse", var location, .. var rest]:
            foreach (var o in await Content(await ConnectAsync(location))
                .BrowseAllAsync(rest.FirstOrDefault() ?? "0", ct))
                Console.WriteLine($"{(o is DidlContainer ? "dir " : "file")} {Clean(o.Id)}  {Clean(o.Title)}");
            break;
        case ["play", var renderer, var server, var id]:
            var content = Content(await ConnectAsync(server));
            var item = await content.GetAsync(id, ct) as DidlItem
                ?? throw new InvalidOperationException("No playable item with this id.");
            await PlayAsync(await ConnectAsync(renderer), item);
            break;
        case ["pause", var location]:
            await (await TransportAsync(location)).PauseAsync(ct);
            break;
        case ["stop", var location]:
            await (await TransportAsync(location)).StopAsync(ct);
            break;
        case ["status", var location]:
            await PrintStatusAsync(await TransportAsync(location));
            break;
        case ["watch", var location]:
            await WatchAsync(await ConnectAsync(location));
            break;
        case ["volume", var location, .. var rest]:
            var rendering = new RenderingControlClient(Need(await ConnectAsync(location), RenderingControl));
            if (rest is [var text] && int.TryParse(text, out var percent)) await rendering.SetVolumeAsync(percent, ct);
            Console.WriteLine($"volume {(await rendering.GetVolumeAsync(ct))?.ToString() ?? "unknown"}");
            break;
        case [] when !Console.IsInputRedirected:
            await InteractiveAsync();
            break;
        default:
            Console.Error.WriteLine("usage: [discover | browse <server> [id] | play <renderer> <server> <id> | "
                + "pause <renderer> | stop <renderer> | status <renderer> | watch <renderer> | "
                + "volume <renderer> [0-100]]\n"
                + "<server> and <renderer> are description URLs, as discover prints them.");
            return 2;
    }
    return 0;
}
catch (OperationCanceledException) when (ct.IsCancellationRequested)
{
    return 0;
}
catch (Exception e) when (IsExpected(e))
{
    Console.Error.WriteLine($"error: {Clean(e.Message)}");
    return 1;
}

static bool IsExpected(Exception e) => e is UpnpException or UpnpParseException or HttpRequestException
    or TimeoutException or InvalidOperationException or UriFormatException;

// Names come from the network: no control characters may reach the terminal.
static string Clean(string text) => string.Concat(text.Where(c => !char.IsControl(c)
    // Direction marks could turn a line around.
    && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format));

static string Name(RemoteDevice device) => Clean(device.Description.Device.FriendlyName);

static RemoteService Need(RemoteDevice device, string type) => device.Service(type)
    ?? throw new InvalidOperationException($"{Name(device)} has no {type.Split(':')[^2]}.");

Task<RemoteDevice> ConnectAsync(string location) => point.ConnectAsync(new Uri(location), ct);

ContentDirectoryClient Content(RemoteDevice device) => new(Need(device, ContentDirectory));

async Task<AVTransportClient> TransportAsync(string location) =>
    new(Need(await ConnectAsync(location), AvTransport));

// On stderr: the output of discover is for reading by programs.
static void AnnounceSearch() => Console.Error.WriteLine("searching for devices, this takes a few seconds ...");

Task<IReadOnlyList<RemoteDevice>> FindAsync(string deviceType) => point.FindAsync(discovery, deviceType,
    (location, e) => Console.Error.WriteLine($"skipped {location}: {Clean(e.Message)}"), ct);

async Task PlayAsync(RemoteDevice renderer, DidlItem item)
{
    var media = item.Resources.FirstOrDefault(r => r.ProtocolInfo.Protocol == "http-get"
        && AVTransportClient.IsWeb(r.Uri)) ?? throw new InvalidOperationException("The item has nothing to play.");
    var transport = new AVTransportClient(Need(renderer, AvTransport));
    await transport.SetUriAsync(media.Uri, item, ct);
    await transport.PlayAsync(ct);
    Console.WriteLine($"playing {Clean(item.Title)} on {Name(renderer)}");
}

// The prompts must get the token: Ctrl+C only cancels it, so that network calls end cleanly.
Task<T> Choose<T>(string title, IEnumerable<T> choices, Func<T, string> label) where T : notnull =>
    new SelectionPrompt<T>().Title(Markup.Escape(Clean(title))).PageSize(20)
        .UseConverter(c => Markup.Escape(Clean(label(c)))).AddChoices(choices).ShowAsync(AnsiConsole.Console, ct);

Task<int> AskAsync(string question) => new TextPrompt<int>(question).ShowAsync(AnsiConsole.Console, ct);

async Task InteractiveAsync()
{
    AnnounceSearch();
    var servers = await FindAsync(MediaServer);
    var renderers = await FindAsync(MediaRenderer);
    if (servers.Count == 0 || renderers.Count == 0)
    {
        Console.Error.WriteLine($"found {servers.Count} servers and {renderers.Count} renderers; both are needed");
        return;
    }
    var server = await Choose("Media server", servers, Name);
    var renderer = await Choose("Renderer", renderers, Name);
    // The renderer fetches the media itself, so the server's links must be on its network.
    RemoteDevice near;
    try
    {
        near = await point.ConnectAsync(server.LocationNear(renderer), ct);
    }
    catch (Exception e) when (IsExpected(e))
    {
        Console.Error.WriteLine($"error: {Clean(e.Message)}; using {server.Location}");
        near = server;
    }
    var content = Content(near);
    var path = new Stack<(string Id, string Title)>([("0", "root")]);
    while (true)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            // Null is the way back, or out at the top.
            var entries = (await content.BrowseAllAsync(path.Peek().Id, ct)).Select(o => new Entry(o));
            var chosen = (await Choose(path.Peek().Title, entries.Prepend(new Entry(null)),
                e => e.Object switch
                {
                    null => path.Count > 1 ? ".." : "(quit)",
                    DidlContainer c => c.Title + "/",
                    var o => o.Title,
                })).Object;
            switch (chosen)
            {
                case null when path.Count == 1:
                    return;
                case null:
                    path.Pop();
                    break;
                case DidlContainer c:
                    path.Push((c.Id, c.Title));
                    break;
                case DidlItem item:
                    await PlayAsync(renderer, item);
                    await ControlAsync(renderer);
                    break;
            }
        }
        catch (Exception e) when (IsExpected(e))
        {
            Console.Error.WriteLine($"error: {Clean(e.Message)}");
            if (!await new ConfirmationPrompt("Try again?").ShowAsync(AnsiConsole.Console, ct)) return;
            if (path.Count > 1) path.Pop();
        }
    }
}

async Task ControlAsync(RemoteDevice renderer)
{
    var transport = new AVTransportClient(Need(renderer, AvTransport));
    var rendering = renderer.Service(RenderingControl) is { } service ? new RenderingControlClient(service) : null;
    while (true)
    {
        var action = await Choose(Name(renderer),
            new[] { "status", "pause", "resume", "seek", "volume", "stop", "back" }, a => a);
        try
        {
            switch (action)
            {
                case "status":
                    await PrintStatusAsync(transport);
                    break;
                case "pause":
                    await transport.PauseAsync(ct);
                    break;
                case "resume":
                    await transport.PlayAsync(ct);
                    break;
                case "seek":
                    await transport.SeekAsync(TimeSpan.FromSeconds(await AskAsync("Second:")), ct);
                    break;
                case "volume" when rendering is not null:
                    Console.WriteLine($"volume {(await rendering.GetVolumeAsync(ct))?.ToString() ?? "unknown"}");
                    await rendering.SetVolumeAsync(await AskAsync("New volume (0-100):"), ct);
                    break;
                case "stop":
                    await transport.StopAsync(ct);
                    return;
                case "back":
                    return;
            }
        }
        catch (Exception e) when (IsExpected(e))
        {
            Console.Error.WriteLine($"error: {Clean(e.Message)}");
        }
    }
}

// Prints what the renderer reports until Ctrl+C.
async Task WatchAsync(RemoteDevice renderer)
{
    var events = services.GetRequiredService<IEventSubscriber>();
    async Task PrintAsync(string type)
    {
        await foreach (var e in events.SubscribeAsync(Need(renderer, type), ct))
            foreach (var v in (e.LastChange?.Variables ?? []).Where(v => !v.Name.Contains("MetaData")))
                Console.WriteLine($"{DateTime.Now:HH:mm:ss} {Clean(v.Name)} = {Clean(v.Value)}");
    }
    // A failed subscription ends the command.
    await await Task.WhenAny(PrintAsync(AvTransport), PrintAsync(RenderingControl));
}

async Task PrintStatusAsync(AVTransportClient transport)
{
    var at = await transport.GetPositionAsync(ct);
    Console.WriteLine($"{Clean(await transport.GetStateAsync(ct))} {Time(at.Position)} / {Time(at.Duration)}");
}

static string Time(TimeSpan? value) => value is { } time ? UpnpDuration.Format(time) : "unknown";

internal sealed record Entry(DidlObject? Object);
