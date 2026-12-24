using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using Upnp.Core;
using Upnp.WebServer;
using Xunit;

namespace Upnp.Hosting.Tests;

/// <summary>A control point's callback listener.</summary>
internal sealed class Listener : IEventNotificationSink, IAsyncDisposable
{
    private readonly UpnpWebServer _server = new(new("test/1 UPnP/1.1 test/1"));
    private readonly Channel<GenaNotification> _events = Channel.CreateUnbounded<GenaNotification>();

    /// <summary>Awaited before an event of this token is answered.</summary>
    public ConcurrentDictionary<string, TaskCompletionSource> Hold { get; } = new();

    public static async Task<Listener> StartAsync()
    {
        var listener = new Listener();
        await listener._server.StartAsync([new(IPAddress.Loopback, 8)], TestContext.Current.CancellationToken);
        listener._server.Map(new("sub", Notifications: listener));
        return listener;
    }

    public Uri Url(string token = "a") => new(_server.BaseAddresses[0], $"sub/callback/{token}");

    public async ValueTask<bool> OnNotifyAsync(GenaNotification notification, CancellationToken ct)
    {
        _events.Writer.TryWrite(notification);
        if (Hold.TryGetValue(notification.Token, out var hold)) await hold.Task;
        return true;
    }

    public async Task<GenaNotification> NextAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        return await _events.Reader.ReadAsync(timeout.Token);
    }

    public async Task AssertSilentAsync()
    {
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.False(_events.Reader.TryRead(out var extra), $"unexpected event {extra?.Sequence}");
    }

    public ValueTask DisposeAsync()
    {
        foreach (var hold in Hold.Values) hold.TrySetResult();
        return _server.DisposeAsync();
    }
}

internal sealed class Clock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
    /// <summary>Somebody set the clock of the machine.</summary>
    public TimeSpan Jump { get; set; }
    public override DateTimeOffset GetUtcNow() => Now + Jump;
    public override long GetTimestamp() => Now.Ticks;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
}

public sealed class EventTests : IAsyncLifetime
{
    private readonly FakeService _service = new();
    private readonly Clock _clock = new();
    private Subscriptions _subscriptions = null!;
    private Listener _listener = null!;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _subscriptions = new(new(new FakeDevice { Services = [_service] }), _clock);
        _listener = await Listener.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _listener.DisposeAsync();
        await _subscriptions.DisposeAsync();
    }

    private void Change(string value) =>
        _subscriptions.Publish(0, new Dictionary<string, string> { ["Status"] = value });

    private SubscriptionResult? Request(IPAddress? source = null, params Uri[] callbacks) =>
        _subscriptions.Subscribe(new("0", callbacks.Length > 0 ? callbacks : [_listener.Url()], null,
            source ?? IPAddress.Loopback, IPAddress.Loopback));

    private SubscriptionResult Subscribe(params Uri[] callbacks)
    {
        var result = Request(null, callbacks);
        Assert.NotNull(result);
        result.ResponseSent!();
        return result;
    }

    [Fact]
    public async Task Setting_the_clock_does_not_end_a_subscription()
    {
        var subscription = Subscribe();
        await _listener.NextAsync();

        _clock.Jump = TimeSpan.FromDays(1);

        Assert.NotNull(_subscriptions.Renew("0", subscription.Sid, null));
    }

    [Fact]
    public async Task A_hanging_callback_leaves_time_for_the_next_one()
    {
        await using var quick = new Subscriptions(new(new FakeDevice { Services = [_service] }))
        {
            SendTimeout = TimeSpan.FromSeconds(2),
        };
        _listener.Hold["hangs"] = new(TaskCreationOptions.RunContinuationsAsynchronously);

        quick.Subscribe(new("0", [_listener.Url("hangs"), _listener.Url("b")], null, IPAddress.Loopback,
            IPAddress.Loopback))!.ResponseSent!();

        Assert.Equal("hangs", (await _listener.NextAsync()).Token);
        Assert.Equal("b", (await _listener.NextAsync()).Token);
    }

    [Fact]
    public async Task A_state_that_cannot_be_read_ends_the_subscription_instead_of_an_empty_event()
    {
        _service.Broken = true;
        var subscription = Subscribe();

        await _listener.AssertSilentAsync();

        Assert.Null(_subscriptions.Renew("0", subscription.Sid, null));
    }

    [Fact]
    public void Only_services_of_the_device_are_known()
    {
        Assert.True(_subscriptions.Knows("0"));
        Assert.False(_subscriptions.Knows("7"));
    }

    [Fact]
    public async Task Subscribe_sends_the_initial_event_with_the_evented_state()
    {
        var subscription = Subscribe();
        var initial = await _listener.NextAsync();
        Assert.StartsWith("uuid:", subscription.Sid);
        Assert.Equal(TimeSpan.FromSeconds(1800), subscription.Timeout);
        Assert.Equal((subscription.Sid, 0u), (initial.Sid, initial.Sequence));
        Assert.Equal("Status", Assert.Single(initial.Properties).Key);
    }

    [Fact]
    public async Task Changes_are_notified_in_order()
    {
        Subscribe();
        await _listener.NextAsync();
        Change("1");
        Change("2");
        var first = await _listener.NextAsync();
        var second = await _listener.NextAsync();
        Assert.Equal((1u, "1"), (first.Sequence, first.Properties["Status"]));
        Assert.Equal((2u, "2"), (second.Sequence, second.Properties["Status"]));
    }

    [Fact]
    public async Task Change_before_the_initial_event_follows_it()
    {
        var subscription = Request();
        Change("1");
        await _listener.AssertSilentAsync();
        subscription!.ResponseSent!();
        Assert.Equal(0u, (await _listener.NextAsync()).Sequence);
        Assert.Equal(1u, (await _listener.NextAsync()).Sequence);
    }

    [Fact]
    public async Task Variables_without_events_are_not_sent()
    {
        Subscribe();
        await _listener.NextAsync();
        _subscriptions.Publish(0, new Dictionary<string, string> { ["Target"] = "1" });
        await _listener.AssertSilentAsync();
    }

    [Fact]
    public async Task Renew_extends_and_unsubscribe_stops_events()
    {
        var subscription = Subscribe();
        await _listener.NextAsync();
        _clock.Now += TimeSpan.FromSeconds(1000);
        Assert.Equal(subscription.Sid, _subscriptions.Renew("0", subscription.Sid, null)!.Sid);
        _clock.Now += TimeSpan.FromSeconds(1000);
        Change("1");
        Assert.Equal(1u, (await _listener.NextAsync()).Sequence);

        Assert.False(_subscriptions.Unsubscribe("1", subscription.Sid));
        Assert.True(_subscriptions.Unsubscribe("0", subscription.Sid));
        Assert.False(_subscriptions.Unsubscribe("0", subscription.Sid));
        Change("2");
        await _listener.AssertSilentAsync();
    }

    [Fact]
    public async Task Expired_subscription_is_gone()
    {
        var subscription = Subscribe();
        await _listener.NextAsync();
        _clock.Now += TimeSpan.FromSeconds(1801);
        Change("1");
        await _listener.AssertSilentAsync();
        Assert.Null(_subscriptions.Renew("0", subscription.Sid, null));
    }

    [Fact]
    public async Task Nothing_queued_is_sent_after_expiry()
    {
        _listener.Hold["a"] = new();
        Subscribe();
        await _listener.NextAsync();
        Change("1");
        _clock.Now += TimeSpan.FromSeconds(1801);
        _listener.Hold["a"].SetResult();
        await _listener.AssertSilentAsync();
    }

    [Fact]
    public async Task Slow_subscriber_does_not_block_others()
    {
        _listener.Hold["slow"] = new();
        Subscribe(_listener.Url("slow"));
        await _listener.NextAsync();
        Subscribe(_listener.Url("fast"));
        Assert.Equal("fast", (await _listener.NextAsync()).Token);
        Change("1");
        var next = await _listener.NextAsync();
        Assert.Equal(("fast", 1u), (next.Token, next.Sequence));
    }

    [Fact]
    public async Task Overflow_drops_the_oldest_and_leaves_a_sequence_gap()
    {
        _listener.Hold["a"] = new();
        Subscribe();
        await _listener.NextAsync();
        for (var i = 1; i <= 105; i++) Change($"{i}");
        _listener.Hold["a"].SetResult();
        var sequences = new List<uint>();
        while (sequences.Count < 100) sequences.Add((await _listener.NextAsync()).Sequence);
        Assert.Equal((6u, 105u), (sequences[0], sequences[^1]));
    }

    [Fact]
    public void Sequence_wraps_to_1()
    {
        Assert.Equal(1u, Subscriptions.Next(0));
        Assert.Equal(1u, Subscriptions.Next(uint.MaxValue));
    }

    [Fact]
    public async Task Second_callback_is_tried()
    {
        var closed = new TcpListener(IPAddress.Loopback, 0);
        closed.Start();
        var port = ((IPEndPoint)closed.LocalEndpoint).Port;
        closed.Stop();
        Subscribe(new Uri($"http://127.0.0.1:{port}/x"), _listener.Url());
        Assert.Equal(0u, (await _listener.NextAsync()).Sequence);
    }

    [Fact]
    public async Task Redirect_is_not_followed()
    {
        using var target = new TcpListener(IPAddress.Loopback, 0);
        using var redirector = new TcpListener(IPAddress.Loopback, 0);
        target.Start();
        redirector.Start();
        Subscribe(new Uri($"http://{redirector.LocalEndpoint}/x"));
        using var client = await redirector.AcceptTcpClientAsync(Ct);
        await client.GetStream().ReadExactlyAsync(new byte[6], Ct);
        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
            $"HTTP/1.1 307 Temporary Redirect\r\nLocation: http://{target.LocalEndpoint}/x\r\n" +
            "Content-Length: 0\r\nConnection: close\r\n\r\n"), Ct);
        await Task.Delay(500, Ct);
        Assert.False(target.Pending());
    }

    [Fact]
    public void Too_many_subscriptions_are_refused()
    {
        for (var i = 0; i < 32; i++) Assert.NotNull(Request());
        Assert.Null(Request());
        for (var host = 2; host <= 4; host++)
            for (var i = 0; i < 32; i++) Assert.NotNull(Request(new IPAddress([127, 0, 0, (byte)host])));
        Assert.Null(Request(IPAddress.Parse("127.0.0.9")));
        _clock.Now += TimeSpan.FromSeconds(1801);
        Assert.NotNull(Request());
    }

    [Fact]
    public async Task Over_http_subscribe_works_and_a_foreign_callback_is_refused()
    {
        await using var server = new UpnpWebServer(new("test/1 UPnP/1.1 test/1"));
        await server.StartAsync([new(IPAddress.Loopback, 8)], Ct);
        server.Map(new("dev", Subscriptions: _subscriptions));
        using var client = new HttpClient();

        async Task<HttpStatusCode> Send(string callback)
        {
            using var request = new HttpRequestMessage(new("SUBSCRIBE"),
                new Uri(server.BaseAddresses[0], "dev/event/0"));
            request.Headers.TryAddWithoutValidation("CALLBACK", $"<{callback}>");
            request.Headers.TryAddWithoutValidation("NT", "upnp:event");
            using var response = await client.SendAsync(request, Ct);
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.PreconditionFailed, await Send("http://192.168.1.99/x"));
        Assert.Equal(HttpStatusCode.OK, await Send(_listener.Url().ToString()));
        Assert.Equal(0u, (await _listener.NextAsync()).Sequence);
    }
}
