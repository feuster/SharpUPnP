using System.Net;
using System.Text;
using Upnp.Core;
using Upnp.Ssdp;
using Xunit;

namespace Upnp.Controller.Tests;

public sealed class EventTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly StubDevice _device = new();
    private readonly ControlPoint _point = new();
    private readonly HttpClient _client = new();
    private readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
    private int _sids;
    private volatile int _renewStatus = 200;

    public void Dispose()
    {
        _stop.Dispose();
        _device.Dispose();
        _point.Dispose();
        _client.Dispose();
    }

    [Fact]
    public async Task Events_end_with_an_error_when_the_local_address_goes()
    {
        var (_, first) = await Subscribe("Second-1800");
        await Task.Delay(200, Ct);
        _interfaces.Leave();
        await Assert.ThrowsAsync<HttpRequestException>(() => first.WaitAsync(TimeSpan.FromSeconds(10), Ct));
    }

    private sealed class Interfaces : INetworkInterfaceProvider
    {
        private bool _gone;
        public event EventHandler? Changed;
        public IReadOnlyList<LocalEndpointInfo> GetEligibleInterfaces() =>
            _gone ? [] : [new(IPAddress.Loopback, 8, 1, "lo")];

        public void Leave()
        {
            _gone = true;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private readonly Interfaces _interfaces = new();

    private async Task<(IAsyncEnumerator<ServiceEvent> Events, Task<bool> First)> Subscribe(string timeout)
    {
        _device.ReplyHeaders["TIMEOUT"] = timeout;
        _device.Reply = (path, _) =>
        {
            if (path == "description.xml") return (200, StubDevice.Description());
            var request = _device.Requests.Last();
            var renewal = _device.RequestHeaders.Last()["SID"] is not null;
            if (request.Method == "SUBSCRIBE" && !renewal) _device.ReplyHeaders["SID"] = $"uuid:{++_sids}";
            // Error pages can be long.
            return (request.Method == "SUBSCRIBE" && renewal ? _renewStatus : 200, new string('x', 3000));
        };
        var service = (await _point.ConnectAsync(_device.Location, Ct)).Service(StubDevice.Cds)!;
        var events = new EventSubscriber(_interfaces).SubscribeAsync(service, _stop.Token)
            .GetAsyncEnumerator(_stop.Token);
        var first = events.MoveNextAsync().AsTask();
        await WaitAsync(() => Subscriptions().Any());
        return (events, first);
    }

    private IEnumerable<System.Collections.Specialized.NameValueCollection> Subscriptions() =>
        _device.Requests.Zip(_device.RequestHeaders).Where(r => r.First.Method == "SUBSCRIBE").Select(r => r.Second);

    private Uri Callback() => new(Subscriptions().First(h => h["CALLBACK"] is not null)["CALLBACK"]!.Trim('<', '>'));

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(50, Ct);
        Assert.True(condition());
    }

    private async Task<HttpStatusCode> Notify(Uri callback, string sid, uint seq, params (string, string)[] values)
    {
        using var request = new HttpRequestMessage(new("NOTIFY"), callback)
        {
            Content = new ByteArrayContent(GenaPropertySetSerializer.Write(
                values.Select(v => KeyValuePair.Create(v.Item1, v.Item2)))),
        };
        request.Headers.Add("NT", "upnp:event");
        request.Headers.Add("NTS", "upnp:propchange");
        request.Headers.Add("SID", sid);
        request.Headers.Add("SEQ", $"{seq}");
        using var response = await _client.SendAsync(request, Ct);
        return response.StatusCode;
    }

    [Fact]
    public async Task Events_arrive_and_leaving_unsubscribes()
    {
        var (events, first) = await Subscribe("Second-1800");
        var last = LastChangeSerializer.Write(new(LastChangeKind.AvTransport,
            [new("TransportState", "PLAYING")]));
        Assert.Equal(HttpStatusCode.OK, await Notify(Callback(), "uuid:1", 0, ("LastChange", last)));
        Assert.True(await first);
        Assert.Equal("PLAYING", events.Current.LastChange!.Variables.Single().Value);

        // Wrong token or wrong subscription: refused.
        Assert.Equal(HttpStatusCode.PreconditionFailed,
            await Notify(new(Callback(), "guess"), "uuid:1", 1, ("A", "1")));
        Assert.Equal(HttpStatusCode.PreconditionFailed, await Notify(Callback(), "uuid:other", 1, ("A", "1")));
        // A broken LastChange is still an event.
        await Notify(Callback(), "uuid:1", 1, ("LastChange", "<broken"));
        Assert.True(await events.MoveNextAsync());
        Assert.Null(events.Current.LastChange);

        var callback = Callback();
        await events.DisposeAsync();
        Assert.Equal("uuid:1", _device.Requests.Zip(_device.RequestHeaders)
            .Single(r => r.First.Method == "UNSUBSCRIBE").Second["SID"]);
        await Assert.ThrowsAsync<HttpRequestException>(() => Notify(callback, "uuid:1", 2, ("A", "1")));
    }

    [Fact]
    public async Task Renews_and_subscribes_again_when_forgotten()
    {
        var (events, first) = await Subscribe("Second-1");
        await WaitAsync(() => Subscriptions().Any(h => h["SID"] == "uuid:1"));
        _renewStatus = 412;
        await WaitAsync(() => Subscriptions().Count(h => h["CALLBACK"] is not null) > 1);
        _renewStatus = 200;
        await WaitAsync(() => _sids > 1 && Subscriptions().Any(h => h["SID"] == $"uuid:{_sids}"));
        Assert.Equal(HttpStatusCode.OK, await Notify(Callback(), $"uuid:{_sids}", 0, ("A", "1")));
        Assert.True(await first);
        await _stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await events.MoveNextAsync());
    }

    [Fact]
    public async Task Vanished_device_ends_the_loop_with_an_error()
    {
        var (_, first) = await Subscribe("Second-1");
        _device.Dispose();
        await Assert.ThrowsAnyAsync<Exception>(() => first.WaitAsync(TimeSpan.FromSeconds(30), Ct));
        Assert.False(first.Exception?.InnerException is null or OperationCanceledException);
    }

    [Fact]
    public async Task Slow_reader_keeps_only_the_newest_events()
    {
        var (events, first) = await Subscribe("Second-1800");
        for (uint i = 0; i < 400; i++) await Notify(Callback(), "uuid:1", i, ("A", $"{i}"));
        Assert.True(await first);
        var last = 0u;
        var count = 0;
        while (last < 399)
        {
            last = events.Current.Sequence;
            count++;
            if (last < 399) Assert.True(await events.MoveNextAsync());
        }
        Assert.InRange(count, 1, 300);
    }
}
