// Temporary SSDP and hosting check tool; phase 6 replaces it with the real controller.
using System.Net;
using Upnp.Core;
using Upnp.Hosting;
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
        case "host":
            var lamp = new Lamp();
            await using (await new UpnpDeviceHost(interfaces).StartAsync(lamp, stop.Token))
            {
                Console.WriteLine($"hosting {lamp.Udn} for {seconds} s");
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
                while (await timer.WaitForNextTickAsync(stop.Token))
                    lamp.Power.Switch(!lamp.Power.On);
            }
            break;
        default:
            Console.WriteLine("usage: discover|host [seconds]");
            break;
    }
}
catch (OperationCanceledException)
{
    // Time is up or Ctrl+C.
}

internal sealed class Lamp : IUpnpDevice
{
    public SwitchPower Power { get; } = new();
    public UniqueDeviceName Udn { get; } = DeviceIdentity.LoadOrCreate("test-lamp");
    public string DeviceType => "urn:schemas-upnp-org:device:BinaryLight:1";
    public string FriendlyName => "SharpUPnP test lamp";
    public string Manufacturer => "SharpUPnP";
    public string ModelName => "Test lamp";
    public IReadOnlyList<IUpnpService> Services => [Power];
    public IReadOnlyList<IUpnpDevice> EmbeddedDevices => [];
}

internal sealed class SwitchPower : IUpnpService
{
    public bool On { get; private set; }
    public string ServiceType => "urn:schemas-upnp-org:service:SwitchPower:1";
    public string ServiceId => "urn:upnp-org:serviceId:SwitchPower";

    public ServiceDescription Description { get; } = new(
        [
            new("SetTarget", [new("newTargetValue", ArgumentDirection.In, "Target")]),
            new("GetTarget", [new("RetTargetValue", ArgumentDirection.Out, "Target")]),
            new("GetStatus", [new("ResultStatus", ArgumentDirection.Out, "Status")]),
        ],
        [
            new("Target", "boolean", false, "0", [], null),
            new("Status", "boolean", true, "0", [], null),
        ]);

    private string Value => On ? "1" : "0";

    public void Switch(bool on)
    {
        On = on;
        Console.WriteLine($"lamp is {(on ? "on" : "off")}");
        StateChanged?.Invoke(this, new(GetEventedState()));
    }

    public ValueTask<SoapResponse> InvokeAsync(SoapRequest request, Uri baseUrl, CancellationToken ct)
    {
        Console.WriteLine($"action {request.ActionName} via {baseUrl.Host}");
        List<KeyValuePair<string, string>> result = [];
        switch (request.ActionName)
        {
            case "SetTarget":
                var value = request.Arguments[0].Value;
                if (value is not ("0" or "1"))
                    throw new UpnpException(UpnpErrorCode.ArgumentValueInvalid, "Argument Value Invalid");
                Switch(value == "1");
                break;
            case "GetTarget":
                result.Add(new("RetTargetValue", Value));
                break;
            default:
                result.Add(new("ResultStatus", Value));
                break;
        }
        return ValueTask.FromResult(new SoapResponse(request.ServiceType, request.ActionName, result));
    }

    public IReadOnlyDictionary<string, string> GetEventedState() =>
        new Dictionary<string, string> { ["Status"] = Value };

    public event EventHandler<StateChangedEventArgs>? StateChanged;
}
