using Upnp.Core;

namespace Upnp.Hosting.Tests;

/// <summary>A switchable lamp: SwitchPower:1 with one evented variable.</summary>
internal sealed class FakeService : IUpnpService
{
    public string ServiceType { get; init; } = "urn:schemas-upnp-org:service:SwitchPower:1";
    public string ServiceId { get; init; } = "urn:upnp-org:serviceId:SwitchPower";

    public ServiceDescription Description { get; init; } = new(
        [
            new("SetTarget", [new("newTargetValue", ArgumentDirection.In, "Target")]),
            new("Mix",
            [
                new("A", ArgumentDirection.In, "Target"), new("B", ArgumentDirection.In, "Target"),
                new("X", ArgumentDirection.Out, "Status"), new("Y", ArgumentDirection.Out, "Status"),
            ]),
        ],
        [
            new("Target", "boolean", false, "0", [], null),
            new("Status", "boolean", true, "0", [], null),
        ]);

    public Func<SoapRequest, Uri, CancellationToken, ValueTask<SoapResponse>> Invoke { get; set; } =
        (request, _, _) => ValueTask.FromResult(new SoapResponse(request.ServiceType, request.ActionName, []));

    public Dictionary<string, string> State { get; } = new() { ["Status"] = "0", ["Target"] = "0" };

    public ValueTask<SoapResponse> InvokeAsync(SoapRequest request, Uri baseUrl, CancellationToken ct) =>
        Invoke(request, baseUrl, ct);

    public bool Broken { get; set; }

    public IReadOnlyDictionary<string, string> GetEventedState() => Broken
        ? throw new InvalidOperationException("broken")
        : new Dictionary<string, string>(State);

    public event EventHandler<StateChangedEventArgs>? StateChanged;

    public bool HasListener => StateChanged is not null;

    public void Change(string name, string value)
    {
        State[name] = value;
        StateChanged?.Invoke(this, new(new Dictionary<string, string> { [name] = value }));
    }
}

internal sealed class FakeDevice : IUpnpDevice
{
    public UniqueDeviceName Udn { get; init; } = new("uuid:5ba7e57d-0000-4000-8000-000000000001");
    public string DeviceType { get; init; } = "urn:schemas-upnp-org:device:BinaryLight:1";
    public string FriendlyName { get; init; } = "Lamp";
    public string Manufacturer => "SharpUPnP";
    public string ModelName => "Test lamp";
    public IReadOnlyList<IUpnpService> Services { get; init; } = [new FakeService()];
    public IReadOnlyList<IUpnpDevice> EmbeddedDevices { get; init; } = [];
    public IReadOnlyList<DeviceIcon> Icons { get; init; } = [];
}
