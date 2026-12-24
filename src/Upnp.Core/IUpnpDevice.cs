namespace Upnp.Core;

/// <summary>A device that can be hosted on the network.</summary>
public interface IUpnpDevice
{
    /// <summary>Unique device name.</summary>
    UniqueDeviceName Udn { get; }
    /// <summary>Device type URN.</summary>
    string DeviceType { get; }
    /// <summary>Name for users.</summary>
    string FriendlyName { get; }
    /// <summary>Manufacturer, required in the device description.</summary>
    string Manufacturer { get; }
    /// <summary>Model, required in the device description.</summary>
    string ModelName { get; }
    /// <summary>Services of this device.</summary>
    IReadOnlyList<IUpnpService> Services { get; }
    /// <summary>Child devices.</summary>
    IReadOnlyList<IUpnpDevice> EmbeddedDevices { get; }
    /// <summary>Pictures of the device, which control points may show.</summary>
    IReadOnlyList<DeviceIcon> Icons => [];
}

/// <summary>A picture of a hosted device.</summary>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
/// <param name="Png">The PNG file.</param>
/// <param name="Depth">Colour depth in bits.</param>
public sealed record DeviceIcon(int Width, int Height, ReadOnlyMemory<byte> Png, int Depth = 24);

/// <summary>A service of a hosted device.</summary>
public interface IUpnpService
{
    /// <summary>Service type URN.</summary>
    string ServiceType { get; }
    /// <summary>Service ID.</summary>
    string ServiceId { get; }
    /// <summary>Actions and state variables.</summary>
    ServiceDescription Description { get; }
    /// <summary>Runs an action.</summary>
    /// <param name="request">The action with its in arguments in the order of the description.</param>
    /// <param name="baseUrl">The device's URL on the interface the request arrived on, ending in "/", to build links from.</param>
    /// <param name="ct">Cancelled when the caller leaves.</param>
    /// <exception cref="UpnpException">The action failed.</exception>
    ValueTask<SoapResponse> InvokeAsync(SoapRequest request, Uri baseUrl, CancellationToken ct);
    /// <summary>Current values of all evented state variables.</summary>
    IReadOnlyDictionary<string, string> GetEventedState();
    /// <summary>Raised when evented state changes.</summary>
    event EventHandler<StateChangedEventArgs>? StateChanged;
}

/// <summary>Changed state variables.</summary>
public sealed class StateChangedEventArgs(IReadOnlyDictionary<string, string> changes) : EventArgs
{
    /// <summary>Variable names and new values.</summary>
    public IReadOnlyDictionary<string, string> Changes { get; } = changes;
}
