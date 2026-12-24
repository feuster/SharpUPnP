using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Upnp.Core;
using Upnp.Ssdp;
using Upnp.WebServer;
using Xunit;

namespace Upnp.Hosting.Tests;

internal sealed class FakeInterfaces : INetworkInterfaceProvider
{
    public IReadOnlyList<LocalEndpointInfo> Current { get; private set; } = [];
    public event EventHandler? Changed;

    public static LocalEndpointInfo Loopback(byte host) => new(new IPAddress([127, 0, 0, host]), 8, 1, "lo");

    public void Set(params LocalEndpointInfo[] endpoints)
    {
        Current = endpoints;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool FailOnce { get; set; }

    public IReadOnlyList<LocalEndpointInfo> GetEligibleInterfaces()
    {
        if (!FailOnce) return Current;
        FailOnce = false;
        throw new IOException("not now");
    }
}

/// <summary>Stands in for SSDP: remembers what it was told to announce.</summary>
internal sealed class FakePublisher(INetworkInterfaceProvider interfaces) : ISsdpPublisher, IAsyncDisposable
{
    public SsdpAdvertisement Ad { get; private set; } = null!;
    public INetworkInterfaceProvider Interfaces => interfaces;
    public int Changes;
    public Func<Task>? ByeBye { get; set; }

    public Task<IAsyncDisposable> PublishAsync(SsdpAdvertisement advertisement, CancellationToken ct)
    {
        Ad = advertisement;
        interfaces.Changed += (_, _) => Interlocked.Increment(ref Changes);
        return Task.FromResult<IAsyncDisposable>(this);
    }

    public Uri Location(byte host) => Ad.Location(new IPAddress([127, 0, 0, host]));

    public async ValueTask DisposeAsync()
    {
        if (ByeBye is { } check) await check();
    }
}

public class HostTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly FakeInterfaces _interfaces = new();
    private readonly FakeService _service = new();
    private readonly HttpClient _client = new();
    private FakePublisher _publisher = null!;

    private Task<IHostedUpnpDevice> StartAsync(params byte[] hosts)
    {
        _interfaces.Set([.. hosts.Select(FakeInterfaces.Loopback)]);
        var host = new UpnpDeviceHost(_interfaces, null, null, list => _publisher = new(list));
        return host.StartAsync(new FakeDevice { Services = [_service] }, Ct);
    }

    private async Task<DeviceDescription> DescriptionAsync(Uri location) =>
        DeviceDescriptionSerializer.Read(await _client.GetByteArrayAsync(location, Ct));

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(50, Ct);
        Assert.True(condition());
    }

    private async Task<string> CallAsync(Uri location, DeviceDescription description, string value)
    {
        var service = description.Device.Services[0];
        using var request = new HttpRequestMessage(HttpMethod.Post,
            description.Resolve(location, service.ControlUrl))
        {
            Content = new ByteArrayContent(SoapSerializer.WriteRequest(
                new(service.ServiceType, "SetTarget", [new("newTargetValue", value)]))),
        };
        request.Headers.TryAddWithoutValidation("SOAPACTION", $"\"{service.ServiceType}#SetTarget\"");
        using var response = await _client.SendAsync(request, Ct);
        return Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(Ct));
    }

    [Fact]
    public async Task Announced_location_serves_the_description()
    {
        await using var running = await StartAsync(1);
        var description = await DescriptionAsync(_publisher.Location(1));
        Assert.Equal("Lamp", description.Device.FriendlyName);
        Assert.Equal(description.ConfigId, _publisher.Ad.ConfigId);
        Assert.Contains("UPnP/1.1 SharpUPnP/", _publisher.Ad.Server);
    }

    [Fact]
    public async Task Icons_are_listed_in_the_description_and_served()
    {
        byte[] png = [0x89, (byte)'P', (byte)'N', (byte)'G', 1, 2, 3];
        _interfaces.Set([FakeInterfaces.Loopback(1)]);
        var host = new UpnpDeviceHost(_interfaces, null, null, list => _publisher = new(list));
        await using var running = await host.StartAsync(new FakeDevice { Icons = [new(48, 48, png)] }, Ct);

        var location = _publisher.Location(1);
        var description = await DescriptionAsync(location);

        var icon = Assert.Single(description.Device.Icons);
        Assert.Equal(("image/png", 48, 48, 24), (icon.MimeType, icon.Width, icon.Height, icon.Depth));
        using var response = await _client.GetAsync(description.Resolve(location, icon.Url), Ct);
        Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(png, await response.Content.ReadAsByteArrayAsync(Ct));
    }

    [Fact]
    public async Task Action_and_events_work_end_to_end()
    {
        await using var listener = await Listener.StartAsync();
        Uri? seenBase = null;
        _service.Invoke = (request, baseUrl, _) =>
        {
            seenBase = baseUrl;
            _service.Change("Status", request.Arguments[0].Value);
            return ValueTask.FromResult(new SoapResponse(request.ServiceType, request.ActionName, []));
        };
        await using var running = await StartAsync(1);
        var location = _publisher.Location(1);
        var description = await DescriptionAsync(location);

        using var subscribe = new HttpRequestMessage(new("SUBSCRIBE"),
            description.Resolve(location, description.Device.Services[0].EventSubUrl!));
        subscribe.Headers.TryAddWithoutValidation("CALLBACK", $"<{listener.Url()}>");
        subscribe.Headers.TryAddWithoutValidation("NT", "upnp:event");
        using var subscribed = await _client.SendAsync(subscribe, Ct);
        Assert.Equal(HttpStatusCode.OK, subscribed.StatusCode);
        Assert.Equal("0", (await listener.NextAsync()).Properties["Status"]);

        Assert.Contains("SetTargetResponse", await CallAsync(location, description, "1"));
        Assert.Equal("1", (await listener.NextAsync()).Properties["Status"]);
        Assert.Equal(new Uri(location, "."), seenBase);
    }

    [Fact]
    public async Task New_address_is_announced_after_its_server_listens()
    {
        await using var running = await StartAsync(1);
        string? fetched = null;
        _publisher.Interfaces.Changed += (_, _) =>
        {
            if (_publisher.Interfaces.GetEligibleInterfaces().Count == 2)
                fetched = _client.GetStringAsync(_publisher.Location(2), Ct).GetAwaiter().GetResult();
        };
        _interfaces.Set(FakeInterfaces.Loopback(1), FakeInterfaces.Loopback(2));
        await WaitAsync(() => fetched is not null);
        Assert.Contains("Lamp", fetched);
    }

    [Fact]
    public async Task Removed_address_stops_listening_and_a_running_call_on_another_survives()
    {
        var release = new TaskCompletionSource();
        var entered = new TaskCompletionSource();
        _service.Invoke = async (request, _, _) =>
        {
            entered.SetResult();
            await release.Task;
            return new(request.ServiceType, request.ActionName, []);
        };
        await using var running = await StartAsync(1, 2);
        var removed = _publisher.Location(2);
        var location = _publisher.Location(1);
        var call = CallAsync(location, await DescriptionAsync(location), "1");
        await entered.Task.WaitAsync(Ct);

        _interfaces.Set(FakeInterfaces.Loopback(1));
        await WaitAsync(() => _publisher.Changes > 0);
        using var fresh = new HttpClient();
        await Assert.ThrowsAsync<HttpRequestException>(() => fresh.GetStringAsync(removed, Ct));
        release.SetResult();
        Assert.Contains("SetTargetResponse", await call);
        Assert.Equal(removed, _publisher.Location(2)); // still answers for a late datagram
    }

    [Fact]
    public async Task Subscriptions_of_a_removed_address_end()
    {
        await using var listener = await Listener.StartAsync();
        await using var running = await StartAsync(1, 2);
        var description = await DescriptionAsync(_publisher.Location(2));
        var events = description.Device.Services[0].EventSubUrl!;

        using var subscribe = new HttpRequestMessage(new("SUBSCRIBE"),
            description.Resolve(_publisher.Location(2), events));
        subscribe.Headers.TryAddWithoutValidation("CALLBACK", $"<{listener.Url()}>");
        subscribe.Headers.TryAddWithoutValidation("NT", "upnp:event");
        using var subscribed = await _client.SendAsync(subscribe, Ct);
        await listener.NextAsync();

        _interfaces.Set(FakeInterfaces.Loopback(1));
        await WaitAsync(() => _publisher.Changes > 0);

        using var renew = new HttpRequestMessage(new("SUBSCRIBE"),
            description.Resolve(_publisher.Location(1), events));
        renew.Headers.TryAddWithoutValidation("SID", subscribed.Headers.GetValues("SID").Single());
        using var renewed = await _client.SendAsync(renew, Ct);
        Assert.Equal(HttpStatusCode.PreconditionFailed, renewed.StatusCode);
    }

    [Fact]
    public async Task Second_device_on_a_fixed_port_is_refused()
    {
        _interfaces.Set();
        var host = new UpnpDeviceHost(_interfaces, new() { Port = 49555 }, null, list => new FakePublisher(list));
        var first = await host.StartAsync(new FakeDevice(), Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(new FakeDevice(), Ct));
        await first.DisposeAsync();
        await (await host.StartAsync(new FakeDevice(), Ct)).DisposeAsync();
    }

    private sealed class Warnings : Microsoft.Extensions.Logging.ILoggerFactory, Microsoft.Extensions.Logging.ILogger
    {
        public volatile string? Last;
        public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) => this;
        public void AddProvider(Microsoft.Extensions.Logging.ILoggerProvider provider) { }
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel,
            Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= Microsoft.Extensions.Logging.LogLevel.Warning) Last = formatter(state, exception);
        }
    }

    [Fact]
    public async Task A_port_in_use_is_logged()
    {
        using var taken = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        taken.Start();
        var port = ((IPEndPoint)taken.LocalEndpoint).Port;
        var log = new Warnings();
        _interfaces.Set(FakeInterfaces.Loopback(1));
        var host = new UpnpDeviceHost(_interfaces, new() { Port = port }, log, list => new FakePublisher(list));
        await using var running = await host.StartAsync(new FakeDevice(), Ct);
        await WaitAsync(() => log.Last?.Contains($"{port}") == true);
    }

    [Fact]
    public async Task Unchanged_set_is_still_forwarded()
    {
        await using var running = await StartAsync(1);
        _interfaces.Set(FakeInterfaces.Loopback(1));
        await WaitAsync(() => _publisher.Changes > 0);
    }

    [Fact]
    public async Task A_change_that_failed_is_still_forwarded()
    {
        await using var running = await StartAsync(1);
        _interfaces.FailOnce = true;

        _interfaces.Set(FakeInterfaces.Loopback(1));

        // Tried again after 5 seconds.
        await WaitAsync(() => _publisher.Changes > 0);
    }

    [Fact]
    public async Task A_failing_byebye_still_takes_the_device_down()
    {
        var running = await StartAsync(1);
        var location = _publisher.Location(1);
        _publisher.ByeBye = () => throw new IOException("no network");

        await Assert.ThrowsAsync<IOException>(async () => await running.DisposeAsync());

        Assert.False(_service.HasListener);
        using var fresh = new HttpClient();
        await Assert.ThrowsAsync<HttpRequestException>(() => fresh.GetStringAsync(location, Ct));
    }

    [Fact]
    public async Task No_network_at_start_is_not_an_error()
    {
        await using var running = await StartAsync();
        Assert.Empty(_publisher.Interfaces.GetEligibleInterfaces());
        _interfaces.Set(FakeInterfaces.Loopback(1));
        await WaitAsync(() => _publisher.Interfaces.GetEligibleInterfaces().Count == 1);
        Assert.Contains("Lamp", await _client.GetStringAsync(_publisher.Location(1), Ct));
    }

    [Fact]
    public async Task Address_that_cannot_be_served_is_not_announced()
    {
        // The web server refuses public addresses, as a bind would refuse a tentative one.
        _interfaces.Set(new LocalEndpointInfo(IPAddress.Parse("8.8.8.8"), 24, 1, "x"), FakeInterfaces.Loopback(1));
        var host = new UpnpDeviceHost(_interfaces, null, null, list => _publisher = new(list));
        await using var running = await host.StartAsync(new FakeDevice(), Ct);
        Assert.Equal(FakeInterfaces.Loopback(1), Assert.Single(_publisher.Interfaces.GetEligibleInterfaces()));
        Assert.NotNull(_publisher.Ad.Location(IPAddress.Parse("8.8.8.8")));
    }

    [Fact]
    public async Task Dispose_sends_byebye_before_closing_and_detaches()
    {
        var running = await StartAsync(1);
        var location = _publisher.Location(1);
        string? duringByeBye = null;
        _publisher.ByeBye = async () => duringByeBye = await _client.GetStringAsync(location, Ct);
        Assert.True(_service.HasListener);

        await running.DisposeAsync();
        await running.DisposeAsync();

        Assert.Contains("Lamp", duringByeBye);
        Assert.False(_service.HasListener);
        using var fresh = new HttpClient();
        await Assert.ThrowsAsync<HttpRequestException>(() => fresh.GetStringAsync(location, Ct));
    }

    [Fact]
    public async Task Dispose_during_a_change_ends_cleanly()
    {
        for (var i = 0; i < 10; i++)
        {
            var running = await StartAsync(1);
            _interfaces.Set(FakeInterfaces.Loopback(2), FakeInterfaces.Loopback(3));
            _service.Change("Status", "1");
            await running.DisposeAsync();
            using var fresh = new HttpClient();
            await Assert.ThrowsAsync<HttpRequestException>(() => fresh.GetStringAsync(_publisher.Location(1), Ct));
        }
    }

    [Fact]
    public async Task Registration_resolves_the_host()
    {
        var services = new ServiceCollection();
        services.AddUpnpDeviceHost(o => o.Port = 0);
        await using var provider = services.BuildServiceProvider();
        Assert.IsType<UpnpDeviceHost>(provider.GetRequiredService<IUpnpDeviceHost>());
    }
}

public class MediaHostTests
{
    private sealed class Source : IUpnpMediaSource, IMediaResourceProvider
    {
        public UniqueDeviceName Udn => new("uuid:media");
        public string DeviceType => "urn:schemas-upnp-org:device:MediaServer:1";
        public string FriendlyName => "m";
        public string Manufacturer => "m";
        public string ModelName => "m";
        public IReadOnlyList<IUpnpService> Services => [];
        public IReadOnlyList<IUpnpDevice> EmbeddedDevices => [];
        public IMediaResourceProvider? Media => this;
        public IMediaResourceProvider? Art => this;

        public ValueTask<MediaResource?> GetAsync(string resourceId, CancellationToken ct) =>
            ValueTask.FromResult<MediaResource?>(new(new MemoryStream(Encoding.ASCII.GetBytes(resourceId)), "audio/mpeg"));
    }

    [Fact]
    public async Task Host_serves_media_and_art_of_the_device()
    {
        var ct = TestContext.Current.CancellationToken;
        var interfaces = new FakeInterfaces();
        interfaces.Set(FakeInterfaces.Loopback(1));
        FakePublisher publisher = null!;
        var host = new UpnpDeviceHost(interfaces, null, null, list => publisher = new(list));
        await using var running = await host.StartAsync(new Source(), ct);
        using var client = new HttpClient();

        Assert.Equal("one", await client.GetStringAsync(new Uri(publisher.Location(1), "media/one"), ct));
        Assert.Equal("two", await client.GetStringAsync(new Uri(publisher.Location(1), "art/two"), ct));
    }
}
