using System.Collections.Concurrent;
using System.Net;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Upnp.Core;
using Upnp.Ssdp;
using Upnp.WebServer;

namespace Upnp.Hosting;

/// <summary>One running device: a web server per address, the announcement and the subscriptions.</summary>
internal sealed class HostedDevice : IHostedUpnpDevice
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    private readonly DeviceDocuments _documents;
    private readonly Subscriptions _subscriptions;
    private readonly INetworkInterfaceProvider _interfaces;
    private readonly UpnpDeviceHostOptions _options;
    private readonly ILoggerFactory _logging;
    // One for all addresses, and kept when they change.
    private readonly UserLimit? _users;
    private readonly Announced _announced = new();
    private readonly Dictionary<IPAddress, (UpnpWebServer Server, LocalEndpointInfo Endpoint)> _servers = [];
    private readonly ConcurrentDictionary<IPAddress, Uri> _locations = new();
    private readonly List<(IUpnpService Service, EventHandler<StateChangedEventArgs> Handler)> _handlers = [];
    private readonly Channel<bool> _changes =
        Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly CancellationTokenSource _stop = new();
    private readonly Lazy<Task> _disposal;
    private readonly Action? _stopped;
    // Servers for the web pages alone: on the loopback addresses, and with a port of their own on every address.
    // Never announced.
    private readonly ConcurrentDictionary<IPAddress, UpnpWebServer> _pages = [];
    private IAsyncDisposable? _publication;
    // The second entry for the web page, announced and served like the device itself.
    private readonly DeviceDocuments? _entry;
    private IAsyncDisposable? _entryPublication;
    private Task _run = Task.CompletedTask;

    public HostedDevice(IUpnpDevice device, INetworkInterfaceProvider interfaces, UpnpDeviceHostOptions options,
        ILoggerFactory logging, Action? stopped = null)
    {
        _stopped = stopped;
        int? webPort = options.WebPort is { } own && own != options.Port ? own : null;
        _documents = new(device, webPort);
        if (options.WebPageEntry && device is IUpnpMediaSource { Web: not null })
            _entry = new(new WebPageDevice(device), webPort, _documents.BasePath);
        _subscriptions = new(_documents, logger: logging.CreateLogger<Subscriptions>()) { Changed = OnHosting };
        _interfaces = interfaces;
        _options = options;
        _users = options.MaxUsers > 0 ? new(options.MaxUsers) : null;
        _logging = logging;
        _disposal = new(StopAsync);
    }

    public async Task StartAsync(Func<INetworkInterfaceProvider, ISsdpPublisher> publisher, CancellationToken ct)
    {
        for (var key = 0; key < _documents.Services.Count; key++)
        {
            var service = _documents.Services[key];
            var serviceKey = key;
            EventHandler<StateChangedEventArgs> handler = (_, e) => Publish(serviceKey, e.Changes);
            service.StateChanged += handler;
            _handlers.Add((service, handler));
        }

        _interfaces.Changed += OnChanged;
        var failed = await ApplyAsync(forward: false, ct).ConfigureAwait(false);
        _publication = await publisher(_announced)
            .PublishAsync(new(_documents.Root, Location, _documents.ConfigId, _options.Server), ct)
            .ConfigureAwait(false);
        if (_entry is not null)
        {
            _entryPublication = await publisher(_announced)
                .PublishAsync(new(_entry.Root,
                    local => new Uri(Location(local), $"{_entry.BasePath}/description.xml"), _entry.ConfigId,
                    _options.Server), ct)
                .ConfigureAwait(false);
        }

        failed |= await ServePagesAsync(ct).ConfigureAwait(false);
        _run = Task.Run(() => RunAsync(failed), CancellationToken.None);
    }

    private IUpnpMediaSource? Source => _documents.Root as IUpnpMediaSource;

    private bool OwnWebPort => _options.WebPort is { } port && port != _options.Port;

    public IReadOnlyList<Uri> WebPages => Source?.Web is null
        ? []
        : [.. (OwnWebPort ? [] : Locations).Concat(_pages.Values.Select(s => s.BaseAddresses[0]))
            .Select(a => new Uri(a, $"{_documents.BasePath}/web/"))];

    /// <summary>Matches the page servers to the addresses. True when a network address could not be served.</summary>
    private async Task<bool> ServePagesAsync(CancellationToken ct)
    {
        if (Source is not { Web: { } web } source) return false;
        var wanted = new Dictionary<IPAddress, int> { [IPAddress.Loopback] = 8, [IPAddress.IPv6Loopback] = 128 };
        if (OwnWebPort)
        {
            foreach (var (address, served) in _servers) wanted[address] = served.Endpoint.PrefixLength;
        }
        else
        {
            foreach (var address in _servers.Keys) wanted.Remove(address);
        }

        foreach (var (address, server) in _pages)
        {
            if (wanted.ContainsKey(address)) continue;
            _pages.TryRemove(address, out _);
            await server.DisposeAsync().ConfigureAwait(false);
        }

        var failed = false;
        var port = _options.WebPort ?? _options.Port;
        foreach (var (address, prefix) in wanted)
        {
            if (_pages.ContainsKey(address)) continue;
            var server = new UpnpWebServer(new(_options.Server, port, [.. _options.AllowedNames], _users),
                _logging.CreateLogger<UpnpWebServer>());
            try
            {
                server.Map(new(_documents.BasePath, Media: source.Media, Art: source.Art, Web: web));
                await server.StartAsync([new(address, prefix)], ct).ConfigureAwait(false);
                _pages[address] = server;
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                // Without IPv6, or with the port taken.
                _logging.CreateLogger<HostedDevice>().LogWarning(e, "No web page on {Address}, port {Port}", address,
                    port);
                await server.DisposeAsync().ConfigureAwait(false);
                // Loopback is not tried over and over: a machine may have none for IPv6.
                failed |= !IPAddress.IsLoopback(address);
            }
        }
        return failed;
    }

    public ValueTask DisposeAsync() => new(_disposal.Value);

    public IReadOnlyList<Uri> Locations => [.. _announced.Current.Select(e => Location(e.Address))];

    public IReadOnlyList<IPAddress> Subscribers => _subscriptions.Sources();

    public event EventHandler? Changed;

    // May be called under a lock: the handlers run elsewhere.
    private void OnHosting() => ThreadPool.QueueUserWorkItem(_ =>
    {
        foreach (var handler in Delegate.EnumerateInvocationList(Changed))
        {
            try
            {
                handler(this, EventArgs.Empty);
            }
            catch (Exception e)
            {
                UpnpDiagnostics.Report(e);
            }
        }
    });

    private async Task StopAsync()
    {
        _interfaces.Changed -= OnChanged;
        await _stop.CancelAsync().ConfigureAwait(false);
        await _run.ConfigureAwait(false);
        try
        {
            // Byebye first, while the descriptions are still served.
            if (_entryPublication is not null) await _entryPublication.DisposeAsync().ConfigureAwait(false);
            if (_publication is not null) await _publication.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await Task.WhenAll(_servers.Values.Select(s => s.Server).Concat(_pages.Values)
                    .Select(s => s.DisposeAsync().AsTask())).ConfigureAwait(false);
                _servers.Clear();
                _pages.Clear();
                await _subscriptions.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                foreach (var (service, handler) in _handlers) service.StateChanged -= handler;
                _stopped?.Invoke();
            }
        }
    }

    private void OnChanged(object? sender, EventArgs e) => _changes.Writer.TryWrite(true);

    // Runs under the service's own locks, perhaps: only queue.
    private void Publish(int serviceKey, IReadOnlyDictionary<string, string> changes)
    {
        try
        {
            _subscriptions.Publish(serviceKey, changes);
        }
        catch (Exception e)
        {
            UpnpDiagnostics.Report(e);
        }
    }

    // All changes of the servers happen here, one after the other.
    private async Task RunAsync(bool failed)
    {
        var stop = _stop.Token;
        // Kept until the change has gone through: a failed try must not lose it.
        var forward = false;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var changed = true;
                using (var wait = CancellationTokenSource.CreateLinkedTokenSource(stop))
                {
                    if (failed) wait.CancelAfter(RetryDelay);
                    try
                    {
                        await _changes.Reader.ReadAsync(wait.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!stop.IsCancellationRequested)
                    {
                        changed = false;
                    }
                }
                forward |= changed;
                failed = await ApplyAsync(forward, stop).ConfigureAwait(false);
                forward = false;
                failed |= await ServePagesAsync(stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
            }
            catch (Exception e)
            {
                UpnpDiagnostics.Report(e);
                failed = true;
            }
        }
    }

    /// <summary>Matches the servers to the addresses. True when an address could not be served.</summary>
    /// <param name="forward">Tell the publisher even if the set is the same: multicast joins may need renewing.</param>
    /// <param name="ct">Stops the start of servers.</param>
    private async Task<bool> ApplyAsync(bool forward, CancellationToken ct)
    {
        var wanted = _interfaces.GetEligibleInterfaces().DistinctBy(e => Key(e.Address))
            .ToDictionary(e => Key(e.Address));
        foreach (var (address, (server, endpoint)) in _servers.ToList())
        {
            if (wanted.TryGetValue(address, out var same) && same == endpoint) continue;
            _servers.Remove(address);
            if (!wanted.ContainsKey(address)) _subscriptions.Drop(address);
            await server.DisposeAsync().ConfigureAwait(false);
        }

        var failed = false;
        foreach (var (address, endpoint) in wanted)
        {
            if (_servers.ContainsKey(address)) continue;
            var server = new UpnpWebServer(new(_options.Server, _options.Port, [.. _options.AllowedNames], _users),
                _logging.CreateLogger<UpnpWebServer>());
            var listening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                if (_entry is not null) server.Map(new(_entry.BasePath, _entry, Icons: _entry));
                server.Map(new(_documents.BasePath, _documents,
                    new ActionDispatcher(_documents, () => new Uri(server.BaseAddresses[0], _documents.BasePath + "/"),
                        _logging.CreateLogger<ActionDispatcher>(), listening.Task),
                    _subscriptions, null, Source?.Media, Source?.Art,
                    OwnWebPort ? null : Source?.Web, _documents));
                await server.StartAsync([new(endpoint.Address, endpoint.PrefixLength)], ct).ConfigureAwait(false);
                listening.SetResult();
                _locations[address] = new Uri(server.BaseAddresses[0], $"{_documents.BasePath}/description.xml");
                _servers[address] = (server, endpoint);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                // For example a new IPv6 address that is still tentative.
                UpnpDiagnostics.Report(e);
                _logging.CreateLogger<HostedDevice>().LogWarning(e,
                    "The device cannot be served on {Address}, port {Port}; trying again", endpoint.Address,
                    _options.Port);
                await server.DisposeAsync().ConfigureAwait(false);
                failed = true;
            }
            catch
            {
                await server.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        var served = wanted.Where(w => _servers.ContainsKey(w.Key)).Select(w => w.Value).ToList();
        if (forward || !served.SequenceEqual(_announced.Current))
        {
            _announced.Set(served);
            OnHosting();
        }
        return failed;
    }

    // Must never throw: that would end the publication. Old entries stay for late datagrams.
    private Uri Location(IPAddress local) =>
        _locations.TryGetValue(Key(local), out var location)
            ? location
            : new UriBuilder("http", Key(local).ToString(), _options.Port,
                $"{_documents.BasePath}/description.xml").Uri;

    // Without the zone.
    private static IPAddress Key(IPAddress address) => new(address.GetAddressBytes());

    /// <summary>What the publisher sees: only addresses whose server listens.</summary>
    private sealed class Announced : INetworkInterfaceProvider
    {
        private volatile IReadOnlyList<LocalEndpointInfo> _current = [];

        public IReadOnlyList<LocalEndpointInfo> Current => _current;

        public event EventHandler? Changed;

        public IReadOnlyList<LocalEndpointInfo> GetEligibleInterfaces() => _current;

        public void Set(IReadOnlyList<LocalEndpointInfo> endpoints)
        {
            _current = endpoints;
            foreach (var handler in Delegate.EnumerateInvocationList(Changed))
            {
                try
                {
                    handler(this, EventArgs.Empty);
                }
                catch (Exception e)
                {
                    UpnpDiagnostics.Report(e);
                }
            }
        }
    }
}
