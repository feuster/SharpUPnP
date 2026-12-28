using System.Globalization;
using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Upnp.Core;

namespace Upnp.Ssdp;

/// <summary>Makes a device known on the network.</summary>
public interface ISsdpPublisher
{
    /// <summary>Announces the device and answers searches until the result is disposed, which sends byebye.</summary>
    /// <param name="advertisement">What to announce.</param>
    /// <param name="ct">Cancels publishing while it starts.</param>
    Task<IAsyncDisposable> PublishAsync(SsdpAdvertisement advertisement, CancellationToken ct);
}

/// <inheritdoc/>
public sealed class SsdpPublisher : ISsdpPublisher
{
    // Below the 1800 UDA asks for: a device that vanished without a byebye is gone after 5 minutes.
    private const int MaxAgeSeconds = 300;
    private const int MaxPendingReplies = 64;

    private readonly INetworkInterfaceProvider _interfaces;
    private readonly ISsdpChannelFactory _channels;
    private readonly ILogger _logger;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    /// <summary>Uses UDP sockets on the given interfaces.</summary>
    public SsdpPublisher(INetworkInterfaceProvider interfaces, ILogger<SsdpPublisher>? logger = null,
        SsdpOptions? options = null)
        : this(interfaces, new UdpChannelFactory((options ?? new()).Ttl, logger), logger, Task.Delay)
    {
    }

    internal SsdpPublisher(INetworkInterfaceProvider interfaces, ISsdpChannelFactory channels, ILogger? logger,
        Func<TimeSpan, CancellationToken, Task> delay)
    {
        _interfaces = interfaces;
        _channels = channels;
        _logger = logger ?? NullLogger.Instance;
        _delay = delay;
    }

    /// <inheritdoc/>
    public async Task<IAsyncDisposable> PublishAsync(SsdpAdvertisement advertisement, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var publication = new Publication(this, advertisement);
        try
        {
            await publication.Started.WaitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            await publication.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        return publication;
    }

    private sealed class Publication : IAsyncDisposable
    {
        private readonly SsdpPublisher _owner;
        private readonly SsdpAdvertisement _ad;
        private readonly List<(string Type, UniqueServiceName Usn)> _entries;
        private readonly SearchResponder _responder;
        private readonly CancellationTokenSource _stop = new();
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Task _run;
        private long _bootId = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        private int _pending;
        private int _disposed;

        public Publication(SsdpPublisher owner, SsdpAdvertisement advertisement)
        {
            _owner = owner;
            _ad = advertisement;
            _entries = AdvertisementSet.Of(advertisement.Device);
            _responder = new(_entries, TimeProvider.System);
            _run = Task.Run(RunAsync);
        }

        public Task Started => _started.Task;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            await _stop.CancelAsync().ConfigureAwait(false);
            await _run.ConfigureAwait(false);
            _stop.Dispose();
        }

        /// <summary>One round per set of addresses.</summary>
        private async Task RunAsync()
        {
            IReadOnlyList<LocalEndpointInfo>? previous = null;
            try
            {
                var stopped = false;
                while (!stopped)
                {
                    using var changed = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                    void OnChanged(object? sender, EventArgs e)
                    {
                        // The event may still be running its handlers when this one is already gone.
                        try
                        {
                            changed.Cancel();
                        }
                        catch (ObjectDisposedException)
                        {
                        }
                    }
                    _owner._interfaces.Changed += OnChanged;
                    try
                    {
                        var endpoints = _owner._interfaces.GetEligibleInterfaces();
                        using var channel = _owner._channels.Open(endpoints, listen: true);
                        await RoundAsync(channel, endpoints, previous, changed.Token).ConfigureAwait(false);
                        previous = endpoints;
                        // Read once: a stop that arrives later gets its own round, and with it the byebye.
                        stopped = _stop.IsCancellationRequested;
                        if (stopped) await ByeByeAsync(channel, endpoints).ConfigureAwait(false);
                    }
                    finally
                    {
                        _owner._interfaces.Changed -= OnChanged;
                    }
                }
            }
            catch (Exception e)
            {
                if (!_started.TrySetException(e))
                {
                    _owner._logger.LogWarning(e, "SSDP publishing stopped");
                    UpnpDiagnostics.Report(e);
                }
            }
            finally
            {
                _started.TrySetCanceled();
            }
        }

        private async Task RoundAsync(ISsdpChannel channel, IReadOnlyList<LocalEndpointInfo> endpoints,
            IReadOnlyList<LocalEndpointInfo>? previous, CancellationToken ct)
        {
            // Ends the receive loop with the round, however the round ends.
            using var round = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task? receiving = null;
            try
            {
                if (previous is not null && endpoints.Except(previous).Any())
                {
                    // UDA 1.1: tell the unaffected interfaces the new BOOTID before anything uses it.
                    var next = Math.Max(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), _bootId + 1);
                    try
                    {
                        await NotifyAsync(channel, endpoints.Intersect(previous), "ssdp:update", next, ct)
                            .ConfigureAwait(false);
                    }
                    finally
                    {
                        // Also when another change cuts this short: some have heard of the new one already.
                        _bootId = next;
                    }
                }

                receiving = ReceiveAsync(channel, round.Token);
                await _owner._delay(TimeSpan.FromMilliseconds(Random.Shared.Next(100)), ct).ConfigureAwait(false);
                await NotifyAsync(channel, endpoints, "ssdp:alive", null, ct).ConfigureAwait(false);
                await _owner._delay(TimeSpan.FromMilliseconds(300), ct).ConfigureAwait(false);
                await NotifyAsync(channel, endpoints, "ssdp:alive", null, ct).ConfigureAwait(false);
                _started.TrySetResult();

                while (true)
                {
                    var seconds = Random.Shared.Next(MaxAgeSeconds / 4, MaxAgeSeconds / 2);
                    await _owner._delay(TimeSpan.FromSeconds(seconds), ct).ConfigureAwait(false);
                    await NotifyAsync(channel, endpoints, "ssdp:alive", null, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Stopped or the addresses changed.
            }
            finally
            {
                await round.CancelAsync().ConfigureAwait(false);
                if (receiving is not null) await receiving.ConfigureAwait(false);
            }
        }

        private async Task ReceiveAsync(ISsdpChannel channel, CancellationToken ct)
        {
            var replies = new List<Task>();
            try
            {
                await foreach (var packet in channel.ReceiveAsync(ct).ConfigureAwait(false))
                {
                    if (!packet.Interface.Contains(packet.Source.Address)) continue;
                    if (!SsdpDatagram.TryParse(packet.Data.Span, out var datagram))
                    {
                        _owner._logger.LogDebug("Dropped a malformed datagram from {Source}", packet.Source);
                        continue;
                    }
                    if (datagram.Kind != SsdpKind.Search)
                        continue;

                    var (matches, maxDelay) = _responder.Answer(datagram, packet.Source.Address, packet.Multicast);
                    replies.RemoveAll(r => r.IsCompleted);
                    foreach (var match in matches)
                    {
                        if (Volatile.Read(ref _pending) >= MaxPendingReplies) break;
                        Interlocked.Increment(ref _pending);
                        replies.Add(ReplyAsync(channel, packet, match, maxDelay * Random.Shared.NextDouble(), ct));
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Stopped or the addresses changed.
            }
            finally
            {
                await Task.WhenAll(replies).ConfigureAwait(false);
            }
        }

        private async Task ReplyAsync(ISsdpChannel channel, SsdpPacket search,
            (string Type, UniqueServiceName Usn) match, TimeSpan delay, CancellationToken ct)
        {
            try
            {
                await _owner._delay(delay, ct).ConfigureAwait(false);
                var headers = Common(match.Usn);
                headers["CACHE-CONTROL"] = $"max-age={MaxAgeSeconds}";
                headers["DATE"] = DateTimeOffset.UtcNow.ToString("r", CultureInfo.InvariantCulture);
                headers["EXT"] = "";
                headers["LOCATION"] = LocationFor(search.Interface);
                headers["SERVER"] = _ad.Server;
                headers["ST"] = match.Type;
                await channel.SendAsync(new SsdpDatagram(SsdpKind.Response, headers).ToBytes(), search.Source,
                    search.Interface, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Stopped or the addresses changed.
            }
            finally
            {
                Interlocked.Decrement(ref _pending);
            }
        }

        // A zone index means nothing to the receiver, so it is not sent.
        private string LocationFor(LocalEndpointInfo endpoint) =>
            _ad.Location(new IPAddress(endpoint.Address.GetAddressBytes())).AbsoluteUri;

        private Dictionary<string, string> Common(UniqueServiceName usn) => new()
        {
            ["USN"] = usn.ToString(),
            ["BOOTID.UPNP.ORG"] = _bootId.ToString(CultureInfo.InvariantCulture),
            ["CONFIGID.UPNP.ORG"] = _ad.ConfigId.ToString(CultureInfo.InvariantCulture),
        };

        private async Task NotifyAsync(ISsdpChannel channel, IEnumerable<LocalEndpointInfo> endpoints, string nts,
            long? nextBootId, CancellationToken ct)
        {
            foreach (var endpoint in endpoints)
            {
                var (destination, host) = SsdpGroup.For(endpoint);
                foreach (var (type, usn) in _entries)
                {
                    var headers = Common(usn);
                    headers["HOST"] = host;
                    headers["NT"] = type;
                    headers["NTS"] = nts;
                    if (nts != "ssdp:byebye") headers["LOCATION"] = LocationFor(endpoint);
                    if (nts == "ssdp:alive")
                    {
                        headers["CACHE-CONTROL"] = $"max-age={MaxAgeSeconds}";
                        headers["SERVER"] = _ad.Server;
                    }
                    if (nextBootId is { } next)
                        headers["NEXTBOOTID.UPNP.ORG"] = next.ToString(CultureInfo.InvariantCulture);

                    await channel.SendAsync(new SsdpDatagram(SsdpKind.Notify, headers).ToBytes(),
                        destination, endpoint, ct).ConfigureAwait(false);
                }
            }
        }

        private async Task ByeByeAsync(ISsdpChannel channel, IReadOnlyList<LocalEndpointInfo> endpoints)
        {
            // Its own time limit: the caller's token may long be cancelled.
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                await NotifyAsync(channel, endpoints, "ssdp:byebye", null, limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                _owner._logger.LogWarning("SSDP byebye timed out");
            }
        }
    }
}
