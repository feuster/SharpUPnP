using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Upnp.Controller;
using Upnp.Core;
using Upnp.Hosting;
using Upnp.Ssdp;
using Xunit;

namespace Upnp.Client.Tests;

public sealed class DeviceTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly string _state = Directory.CreateTempSubdirectory("renderer").FullName;

    public void Dispose() => Directory.Delete(_state, recursive: true);

    private sealed class Loopback : INetworkInterfaceProvider, ISsdpPublisher, IAsyncDisposable
    {
        public SsdpAdvertisement? Ad { get; private set; }
        public event EventHandler? Changed { add { } remove { } }
        public IReadOnlyList<LocalEndpointInfo> GetEligibleInterfaces() => [new(IPAddress.Loopback, 8, 1, "lo")];

        public Task<IAsyncDisposable> PublishAsync(SsdpAdvertisement advertisement, CancellationToken ct)
        {
            Ad = advertisement;
            return Task.FromResult<IAsyncDisposable>(this);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Our_controller_plays_on_our_renderer_and_hears_of_it()
    {
        var network = new Loopback();
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton<IUpnpDeviceHost>(new UpnpDeviceHost(network, null, null, _ => network));
        builder.Services.AddUpnpMediaRenderer<NullPlaybackBackend>(o =>
        {
            o.FriendlyName = "Test renderer";
            o.StateDirectory = _state;
        });
        using var app = builder.Build();
        await app.StartAsync(Ct);
        for (var i = 0; i < 100 && network.Ad is null; i++) await Task.Delay(50, Ct);

        var renderer = app.Services.GetRequiredService<IUpnpMediaRenderer>();
        for (var i = 0; i < 100 && renderer.Device is null; i++) await Task.Delay(50, Ct);
        Assert.Equal("Test renderer", renderer.FriendlyName);
        Assert.Equal(network.Ad!.Location(IPAddress.Loopback), Assert.Single(renderer.Device!.Locations));
        Assert.Empty(renderer.Device.Subscribers);
        var changes = 0;
        renderer.Device.Changed += (_, _) => Interlocked.Increment(ref changes);

        using var point = new ControlPoint();
        var device = await point.ConnectAsync(network.Ad!.Location(IPAddress.Loopback), Ct);
        Assert.Equal("Test renderer", device.Description.Device.FriendlyName);
        Assert.Equal("urn:schemas-upnp-org:device:MediaRenderer:1", device.Description.Device.DeviceType);
        Assert.True(File.Exists(Path.Combine(_state, "mediarenderer.udn")));

        var connections = device.Service("urn:schemas-upnp-org:service:ConnectionManager:1")!;
        var sink = (await connections.InvokeAsync("GetProtocolInfo", [], Ct))["Sink"];
        Assert.Contains("http-get:*:audio/mpeg:*", sink);
        var connection = await connections.InvokeAsync("GetCurrentConnectionInfo", [new("ConnectionID", "0")], Ct);
        Assert.Equal(("0", "0", "Input"),
            (connection["RcsID"], connection["AVTransportID"], connection["Direction"]));

        var renderingService = device.Service("urn:schemas-upnp-org:service:RenderingControl:1")!;
        var rendering = new RenderingControlClient(renderingService);
        var transport = new AVTransportClient(device.Service("urn:schemas-upnp-org:service:AVTransport:1")!);

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        await using var events = new EventSubscriber(network).SubscribeAsync(renderingService, limit.Token)
            .GetAsyncEnumerator(limit.Token);
        async Task<string> Next(string name)
        {
            while (await events.MoveNextAsync())
                if (events.Current.LastChange?.Variables.FirstOrDefault(v => v.Name == name) is { } variable)
                    return variable.Value;
            throw new InvalidOperationException("No more events.");
        }
        Assert.Equal("100", await Next("Volume"));
        await rendering.SetVolumeAsync(30, Ct);
        Assert.Equal("30", await Next("Volume"));
        Assert.Equal(30, await rendering.GetVolumeAsync(Ct));
        await rendering.SetMuteAsync(true, Ct);
        Assert.Equal("1", await Next("Mute"));

        async Task<int> Error(string action, params KeyValuePair<string, string>[] arguments) =>
            (await Assert.ThrowsAsync<UpnpException>(() => renderingService.InvokeAsync(action, arguments, Ct)))
            .Code.Value;
        KeyValuePair<string, string> instance = new("InstanceID", "0"), master = new("Channel", "Master");
        Assert.Equal(601, await Error("SetVolume", instance, master, new("DesiredVolume", "101")));
        Assert.Equal(402, await Error("SetMute", instance, master, new("DesiredMute", "maybe")));
        Assert.Equal(402, await Error("GetVolume", instance, new("Channel", "LF")));
        Assert.Equal(702, await Error("GetVolume", new("InstanceID", "1"), master));
        Assert.Equal(701, await Error("SelectPreset", instance, new("PresetName", "Loud")));
        await renderingService.InvokeAsync("SelectPreset", [instance, new("PresetName", "FactoryDefaults")], Ct);
        Assert.Equal((100, false), (await rendering.GetVolumeAsync(Ct), await rendering.GetMuteAsync(Ct)));

        var uri = new Uri("http://127.0.0.1:1/a.mp3");
        var item = new DidlItem("1", "0", "Song", "object.item.audioItem",
            [new(uri, new("http-get", "*", "audio/mpeg", "*"), null, TimeSpan.FromMinutes(1))]);
        await transport.SetUriAsync(uri, item, Ct);
        await transport.PlayAsync(Ct);
        Assert.Equal("PLAYING", await transport.GetStateAsync(Ct));
        await transport.SeekAsync(TimeSpan.FromSeconds(30), Ct);
        var position = await transport.GetPositionAsync(Ct);
        Assert.InRange(position.Position!.Value, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(40));
        Assert.Equal(TimeSpan.FromMinutes(1), position.Duration);
        await transport.PauseAsync(Ct);
        Assert.Equal("PAUSED_PLAYBACK", await transport.GetStateAsync(Ct));
        await transport.StopAsync(Ct);
        Assert.Equal("STOPPED", await transport.GetStateAsync(Ct));

        Assert.Equal(IPAddress.Loopback, Assert.Single(renderer.Device.Subscribers));
        await events.DisposeAsync();
        Assert.Empty(renderer.Device.Subscribers);
        for (var i = 0; i < 100 && Volatile.Read(ref changes) < 2; i++) await Task.Delay(20, Ct);
        Assert.True(changes >= 2);
        await app.StopAsync(Ct);
    }
}
