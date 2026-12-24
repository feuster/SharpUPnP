using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Upnp.Core;
using Upnp.WebServer;

namespace Upnp.Hosting;

/// <summary>The GENA subscriptions of one device tree (UDA 1.1, 4).</summary>
internal sealed class Subscriptions(DeviceDocuments documents, TimeProvider? time = null, ILogger? logger = null)
    : IEventSubscriptionHandler, IAsyncDisposable
{
    private const int MaxTotal = 128;
    private const int MaxPerSource = 32;
    private const int MaxCallbacks = 3;
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(1800);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ILogger _logger = logger ?? NullLogger.Instance;
    private readonly Dictionary<string, Subscription> _active = new(StringComparer.Ordinal);
    private readonly HashSet<Task> _senders = [];
    private readonly Lock _lock = new();
    private bool _disposed;

    /// <summary>Told when a subscription comes or goes; may be called under the lock.</summary>
    public Action? Changed { get; init; }

    public IReadOnlyList<IPAddress> Sources()
    {
        lock (_lock)
        {
            Purge();
            return [.. _active.Values.Select(s => s.Source).Distinct()];
        }
    }

    /// <summary>How long all callbacks of one event have together.</summary>
    public TimeSpan SendTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public bool Knows(string service) => documents.Find(service, out _) is not null;

    public static uint Next(uint sequence) => sequence == uint.MaxValue ? 1 : sequence + 1;

    public SubscriptionResult? Subscribe(SubscribeRequest request)
    {
        if (documents.Find(request.Service, out var key) is not { } service
            || !service.Description.StateVariables.Any(v => v.SendEvents))
            return null;
        lock (_lock)
        {
            Purge();
            if (_disposed || _active.Count >= MaxTotal
                || _active.Values.Count(s => s.Source.Equals(request.RemoteAddress)) >= MaxPerSource)
                return null;
            var subscription = new Subscription($"uuid:{Guid.NewGuid()}", key, service, request.RemoteAddress,
                request.LocalAddress, [.. request.Callbacks.Take(MaxCallbacks)], SendTimeout, _logger)
            {
                Expires = Deadline(),
            };
            _active.Add(subscription.Sid, subscription);
            _logger.LogDebug("GENA SUBSCRIBE from {Source} to {Service}", request.RemoteAddress, service.ServiceId);
            Changed?.Invoke();
            return new(subscription.Sid, Duration, () => Start(subscription));
        }
    }

    public SubscriptionResult? Renew(string service, string sid, TimeSpan? timeout)
    {
        lock (_lock)
        {
            if (Get(service, sid) is not { } subscription) return null;
            subscription.Expires = Deadline();
            return new(sid, Duration);
        }
    }

    public bool Unsubscribe(string service, string sid)
    {
        lock (_lock)
        {
            if (Get(service, sid) is not { } subscription) return false;
            _logger.LogDebug("GENA UNSUBSCRIBE from {Source}", subscription.Source);
            Remove(subscription);
            return true;
        }
    }

    /// <summary>Ends the subscriptions made on an address that is gone: their events could never leave.</summary>
    public void Drop(IPAddress local)
    {
        var gone = local.GetAddressBytes();
        lock (_lock)
        {
            foreach (var subscription in _active.Values
                .Where(s => s.Local.GetAddressBytes().AsSpan().SequenceEqual(gone)).ToList())
                Remove(subscription);
        }
    }

    /// <summary>Queues an event for every subscriber of a service. Never waits for one.</summary>
    public void Publish(int serviceKey, IReadOnlyDictionary<string, string> changes)
    {
        var evented = Evented(documents.Services[serviceKey], changes);
        if (evented.Count == 0) return;
        var body = GenaPropertySetSerializer.Write(evented);
        lock (_lock)
        {
            Purge();
            foreach (var subscription in _active.Values)
                if (subscription.ServiceKey == serviceKey) subscription.Queue(body);
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task[] senders;
        lock (_lock)
        {
            _disposed = true;
            foreach (var subscription in _active.Values.ToList()) Remove(subscription);
            senders = [.. _senders];
        }
        await Task.WhenAll(senders).ConfigureAwait(false);
    }

    private static List<KeyValuePair<string, string>> Evented(IUpnpService service,
        IReadOnlyDictionary<string, string> values) =>
        [.. values.Where(v => service.Description.StateVariables.Any(s => s.SendEvents && s.Name == v.Key))];

    private Subscription? Get(string service, string sid)
    {
        Purge();
        return documents.Find(service, out var key) is not null && _active.TryGetValue(sid, out var found)
            && found.ServiceKey == key
                ? found
                : null;
    }

    private bool Alive(Subscription subscription)
    {
        lock (_lock)
        {
            Purge();
            return _active.ContainsKey(subscription.Sid);
        }
    }

    // In timestamps: the wall clock can be set, and a subscription must not end or live on for that.
    private long Deadline() => _time.GetTimestamp() + (long)(Duration.TotalSeconds * _time.TimestampFrequency);

    private void Purge()
    {
        var now = _time.GetTimestamp();
        foreach (var subscription in _active.Values.Where(s => s.Expires <= now).ToList()) Remove(subscription);
    }

    private void End(Subscription subscription)
    {
        lock (_lock)
        {
            if (_active.ContainsKey(subscription.Sid)) Remove(subscription);
        }
    }

    private void Remove(Subscription subscription)
    {
        _active.Remove(subscription.Sid);
        subscription.Cancel();
        Changed?.Invoke();
    }

    // Runs once the subscriber has its SID. Returns at once: the web server waits for it.
    private void Start(Subscription subscription)
    {
        lock (_lock)
        {
            if (!_active.ContainsKey(subscription.Sid)) return;
            var sender = Task.Run(() => subscription.RunAsync(() => Evented(subscription.Service,
                subscription.Service.GetEventedState()), () => Alive(subscription), () => End(subscription)));
            _senders.Add(sender);
            sender.ContinueWith(done =>
            {
                lock (_lock) _senders.Remove(done);
            }, TaskScheduler.Default);
        }
    }
}
