using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Upnp.Core;
using Upnp.Hosting;
using Upnp.Ssdp;
using Xunit;

namespace Upnp.Server.Tests;

public sealed class RegistrationTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly MediaFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private sealed class Loopback : INetworkInterfaceProvider, ISsdpPublisher, IAsyncDisposable
    {
        public SsdpAdvertisement? Ad { get; private set; }
        public bool Stopped { get; private set; }
        public event EventHandler? Changed { add { } remove { } }
        public IReadOnlyList<LocalEndpointInfo> GetEligibleInterfaces() => [new(IPAddress.Loopback, 8, 1, "lo")];

        public Task<IAsyncDisposable> PublishAsync(SsdpAdvertisement advertisement, CancellationToken ct)
        {
            Ad = advertisement;
            return Task.FromResult<IAsyncDisposable>(this);
        }

        public ValueTask DisposeAsync()
        {
            Stopped = true;
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task Server_starts_is_browsed_streams_a_range_and_stops()
    {
        _folder.File("a.wav", MediaFolder.Wav());
        var network = new Loopback();
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton<IUpnpDeviceHost>(new UpnpDeviceHost(network, null, null, _ => network));
        builder.Services.AddSingleton(new FolderLibraryOptions { Folders = { _folder.Root } });
        builder.Services.AddUpnpMediaServer<FolderLibrary>(o =>
        {
            o.FriendlyName = "Test server";
            o.StateDirectory = _folder.Outside;
        });
        using var app = builder.Build();
        await app.StartAsync(Ct);
        for (var i = 0; i < 100 && network.Ad is null; i++) await Task.Delay(50, Ct);

        var location = network.Ad!.Location(IPAddress.Loopback);
        using var client = new HttpClient();
        var description = DeviceDescriptionSerializer.Read(await client.GetByteArrayAsync(location, Ct));
        Assert.Equal("Test server", description.Device.FriendlyName);
        Assert.True(File.Exists(Path.Combine(_folder.Outside, "mediaserver.udn")));

        var service = description.Device.Services.Single(s => s.ServiceType.Contains("ContentDirectory"));
        async Task<string> Browse()
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, description.Resolve(location, service.ControlUrl))
            {
                Content = new ByteArrayContent(SoapSerializer.WriteRequest(new(service.ServiceType, "Search",
                [
                    new("ContainerID", "0"), new("SearchCriteria", "upnp:class derivedfrom \"object.item\""),
                    new("Filter", "*"), new("StartingIndex", "0"), new("RequestedCount", "0"), new("SortCriteria", ""),
                ]))),
            };
            request.Headers.TryAddWithoutValidation("SOAPACTION", $"\"{service.ServiceType}#Search\"");
            using var response = await client.SendAsync(request, Ct);
            var reply = SoapSerializer.ReadResponse(await response.Content.ReadAsByteArrayAsync(Ct));
            return reply.Arguments.Single(a => a.Key == "Result").Value;
        }

        var didl = await Browse();
        for (var i = 0; i < 100 && DidlLiteSerializer.Read(didl).Count == 0; i++)
        {
            await Task.Delay(50, Ct);
            didl = await Browse();
        }
        var item = Assert.IsType<DidlItem>(Assert.Single(DidlLiteSerializer.Read(didl)));

        using var range = new HttpRequestMessage(HttpMethod.Get, item.Resources[0].Uri);
        range.Headers.Range = new(0, 3);
        using var part = await client.SendAsync(range, Ct);
        Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(await part.Content.ReadAsByteArrayAsync(Ct)));

        await app.StopAsync(Ct);
        Assert.True(network.Stopped);
        using var fresh = new HttpClient();
        await Assert.ThrowsAsync<HttpRequestException>(() => fresh.GetStringAsync(location, Ct));
    }
}
