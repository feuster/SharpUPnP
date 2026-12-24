using System.Net;
using Upnp.Core;
using Xunit;

namespace Upnp.WebServer.Tests;

public class GenaTests
{
    private sealed class Events : IEventSubscriptionHandler, IEventNotificationSink
    {
        public bool Knows(string service) => service == "cds";

        public bool Full { get; init; }
        public SubscribeRequest? Subscribed { get; private set; }
        public (string Service, string Sid, TimeSpan? Timeout)? Renewed { get; private set; }
        public GenaNotification? Notified { get; private set; }
        public TaskCompletionSource Sent { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public SubscriptionResult? Subscribe(SubscribeRequest request)
        {
            Subscribed = request;
            return Full ? null : new("uuid:1", TimeSpan.FromSeconds(1800), () => Sent.SetResult());
        }

        public SubscriptionResult? Renew(string service, string sid, TimeSpan? timeout)
        {
            Renewed = (service, sid, timeout);
            return sid == "uuid:1" ? new(sid, TimeSpan.FromSeconds(300)) : null;
        }

        public bool Unsubscribe(string service, string sid) => sid == "uuid:1";

        public ValueTask<bool> OnNotifyAsync(GenaNotification notification, CancellationToken ct)
        {
            Notified = notification;
            return ValueTask.FromResult(notification.Sid == "uuid:1");
        }
    }

    private static HttpRequestMessage Request(string method, string path, params (string Name, string Value)[] headers)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
        return request;
    }

    private static async Task<HttpResponseMessage> Send(Events events, HttpRequestMessage request)
    {
        await using var server = await Web.Start();
        using var route = server.Map(new("/dev", Subscriptions: events, Notifications: events));
        using var client = Web.Client(server);
        return await client.SendAsync(request, Web.Ct);
    }

    private static HttpRequestMessage Subscribe(params (string, string)[] headers) =>
        Request("SUBSCRIBE", "/dev/event/cds", headers);

    [Fact]
    public async Task Subscribe_returns_sid_and_timeout_and_then_reports_the_response_sent()
    {
        var events = new Events();

        var response = await Send(events, Subscribe(("CALLBACK", "<http://127.0.0.1:5000/cb>"), ("NT", "upnp:event"),
            ("TIMEOUT", "Second-900")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("uuid:1", response.Headers.GetValues("SID").Single());
        Assert.Equal("Second-1800", response.Headers.GetValues("TIMEOUT").Single());
        Assert.Equal("cds", events.Subscribed!.Service);
        Assert.Equal("http://127.0.0.1:5000/cb", Assert.Single(events.Subscribed.Callbacks).AbsoluteUri);
        Assert.Equal(TimeSpan.FromSeconds(900), events.Subscribed.Timeout);
        Assert.Equal(IPAddress.Loopback, events.Subscribed.RemoteAddress);
        await events.Sent.Task.WaitAsync(TimeSpan.FromSeconds(5), Web.Ct);
    }

    [Theory]
    [InlineData("<http://10.0.0.1/cb>")]
    [InlineData("<http://printer.local/cb>")]
    [InlineData("<https://127.0.0.1/cb>")]
    [InlineData("http://127.0.0.1/cb")]
    [InlineData("")]
    public async Task Foreign_or_unusable_callback_is_412(string callback)
    {
        var events = new Events();

        var response = await Send(events, Subscribe(("CALLBACK", callback), ("NT", "upnp:event")));

        Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
        Assert.Null(events.Subscribed);
    }

    [Fact]
    public async Task Only_the_first_few_callbacks_are_kept()
    {
        var events = new Events();

        await Send(events, Subscribe(("CALLBACK", string.Concat(Enumerable.Range(1, 9)
            .Select(i => $"<http://127.0.0.1/{i}>"))), ("NT", "upnp:event")));

        Assert.Equal(["/1", "/2", "/3", "/4"], events.Subscribed!.Callbacks.Select(c => c.AbsolutePath));
    }

    [Fact]
    public async Task A_service_the_device_does_not_have_is_404()
    {
        var events = new Events();

        var response = await Send(events, Request("SUBSCRIBE", "/dev/event/nope",
            [("CALLBACK", "<http://127.0.0.1/cb>"), ("NT", "upnp:event")]));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Only_callbacks_to_the_sender_are_kept()
    {
        var events = new Events();

        await Send(events, Subscribe(("CALLBACK", "<http://10.0.0.1/a><http://127.0.0.1/b>"), ("NT", "upnp:event")));

        Assert.Equal("/b", Assert.Single(events.Subscribed!.Callbacks).AbsolutePath);
    }

    [Theory]
    [InlineData("SUBSCRIBE", "NT", "upnp:other", null, null, HttpStatusCode.PreconditionFailed)]
    [InlineData("SUBSCRIBE", "SID", "uuid:1", "NT", "upnp:event", HttpStatusCode.BadRequest)]
    [InlineData("SUBSCRIBE", "SID", "uuid:2", null, null, HttpStatusCode.PreconditionFailed)]
    [InlineData("UNSUBSCRIBE", "SID", "uuid:1", null, null, HttpStatusCode.OK)]
    [InlineData("UNSUBSCRIBE", "SID", "uuid:2", null, null, HttpStatusCode.PreconditionFailed)]
    [InlineData("UNSUBSCRIBE", "SID", "uuid:1", "CALLBACK", "<http://127.0.0.1/>", HttpStatusCode.BadRequest)]
    [InlineData("UNSUBSCRIBE", "NT", "upnp:event", null, null, HttpStatusCode.PreconditionFailed)]
    [InlineData("GET", "SID", "uuid:1", null, null, HttpStatusCode.MethodNotAllowed)]
    public async Task Subscription_status_codes(string method, string name, string value, string? name2,
        string? value2, HttpStatusCode expected)
    {
        var headers = new List<(string, string)> { (name, value) };
        if (name2 is not null) headers.Add((name2, value2!));

        var response = await Send(new Events(), Request(method, "/dev/event/cds", [.. headers]));

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task Renew_passes_the_timeout()
    {
        var events = new Events();

        var response = await Send(events, Subscribe(("SID", "uuid:1"), ("TIMEOUT", "Second-infinite")));

        Assert.Equal("Second-300", response.Headers.GetValues("TIMEOUT").Single());
        Assert.Equal(("cds", "uuid:1", (TimeSpan?)null), events.Renewed);
    }

    [Fact]
    public async Task Full_handler_is_503()
    {
        var response = await Send(new Events { Full = true },
            Subscribe(("CALLBACK", "<http://127.0.0.1/cb>"), ("NT", "upnp:event")));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    private static HttpRequestMessage Notify(string sid = "uuid:1", string? seq = "0", string nts = "upnp:propchange",
        byte[]? body = null)
    {
        var request = Request("NOTIFY", "/dev/callback/tok", ("NT", "upnp:event"), ("NTS", nts), ("SID", sid));
        if (seq is not null) request.Headers.TryAddWithoutValidation("SEQ", seq);
        request.Content = new ByteArrayContent(body ?? GenaPropertySetSerializer.Write([new("SystemUpdateID", "5")]));
        return request;
    }

    [Fact]
    public async Task Notify_delivers_properties()
    {
        var events = new Events();

        var response = await Send(events, Notify(seq: "3"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("tok", events.Notified!.Token);
        Assert.Equal(3u, events.Notified.Sequence);
        Assert.Equal("5", events.Notified.Properties["SystemUpdateID"]);
    }

    [Theory]
    [InlineData("uuid:2", "0", "upnp:propchange", HttpStatusCode.PreconditionFailed)]
    [InlineData("uuid:1", null, "upnp:propchange", HttpStatusCode.BadRequest)]
    [InlineData("uuid:1", "-1", "upnp:propchange", HttpStatusCode.BadRequest)]
    [InlineData("uuid:1", "0", "upnp:other", HttpStatusCode.PreconditionFailed)]
    [InlineData("", "0", "upnp:propchange", HttpStatusCode.PreconditionFailed)]
    public async Task Notify_status_codes(string sid, string? seq, string nts, HttpStatusCode expected) =>
        Assert.Equal(expected, (await Send(new Events(), Notify(sid, seq, nts))).StatusCode);

    [Fact]
    public async Task Bad_or_oversized_notify_is_refused()
    {
        var bad = await Send(new Events(), Notify(body: "<x"u8.ToArray()));
        var big = await Send(new Events(), Notify(body: new byte[256 * 1024 + 1]));

        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, big.StatusCode);
    }
}
