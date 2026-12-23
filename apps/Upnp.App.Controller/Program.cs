// Temporary SSDP check tool; phase 6 replaces it with the real controller.
using System.Net;
using Upnp.Core;
using Upnp.Ssdp;

UpnpDiagnostics.ErrorOccurred += (_, error) => Console.Error.WriteLine($"error: {error.Exception.Message}");
using var interfaces = new NetworkInterfaceProvider();
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
var seconds = args.Length > 1 && int.TryParse(args[1], out var s) ? s : 20;
stop.CancelAfter(TimeSpan.FromSeconds(seconds));

foreach (var i in interfaces.GetEligibleInterfaces())
    Console.WriteLine($"interface {i.InterfaceName} {i.Address}/{i.PrefixLength}");

try
{
    switch (args.FirstOrDefault())
    {
        case "discover":
            var discovery = new SsdpDiscovery(interfaces);
            var listening = Task.Run(async () =>
            {
                await foreach (var n in discovery.ListenAsync(stop.Token))
                    Console.WriteLine($"{n.Kind,-7} {n.Usn} {n.Location}");
            });
            await foreach (var m in discovery.SearchAsync("upnp:rootdevice", 3, stop.Token))
                Console.WriteLine($"found   {m.Usn} {m.Location}");
            await listening;
            break;
        case "announce":
            var publisher = new SsdpPublisher(interfaces);
            await using (await publisher.PublishAsync(new(new DummyDevice(),
                             address => new UriBuilder("http", address.ToString(), 8080, "description.xml").Uri, 1,
                             $"{Environment.OSVersion.Platform}/{Environment.OSVersion.Version} UPnP/1.1 SharpUPnP/0.1"), stop.Token))
            {
                Console.WriteLine($"announcing for {seconds} s");
                await Task.Delay(Timeout.Infinite, stop.Token);
            }
            break;
        default:
            Console.WriteLine("usage: discover|announce [seconds]");
            break;
    }
}
catch (OperationCanceledException)
{
    // Time is up or Ctrl+C.
}

internal sealed class DummyDevice : IUpnpDevice
{
    public UniqueDeviceName Udn { get; } = new("uuid:5ba7e57d-0000-4000-8000-" + Environment.ProcessId.ToString("x12"));
    public string DeviceType => "urn:schemas-upnp-org:device:Basic:1";
    public string FriendlyName => "SharpUPnP test device";
    public string Manufacturer => "SharpUPnP";
    public string ModelName => "Test";
    public IReadOnlyList<IUpnpService> Services => [];
    public IReadOnlyList<IUpnpDevice> EmbeddedDevices => [];
}
