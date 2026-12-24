using Upnp.Core;

namespace Upnp.Client;

/// <summary>A MediaRenderer:1 device over a renderer control.</summary>
public sealed class MediaRendererDevice : IUpnpDevice, IDisposable
{
    /// <summary>Describes a renderer that can play the given protocols.</summary>
    public MediaRendererDevice(IMediaRendererControl control, IReadOnlyList<ProtocolInfo> protocols,
        UniqueDeviceName udn, string friendlyName)
    {
        Udn = udn;
        FriendlyName = friendlyName;
        Services =
        [
            new AVTransportService(control), new RenderingControlService(control),
            new RendererConnectionManager(protocols),
        ];
    }

    /// <inheritdoc/>
    public UniqueDeviceName Udn { get; }
    /// <inheritdoc/>
    public string DeviceType => "urn:schemas-upnp-org:device:MediaRenderer:1";
    /// <inheritdoc/>
    public string FriendlyName { get; }
    /// <inheritdoc/>
    public string Manufacturer => ProductInfo.Name;
    /// <inheritdoc/>
    public string ModelName => $"{ProductInfo.Name} Media Renderer";
    /// <inheritdoc/>
    public IReadOnlyList<IUpnpService> Services { get; }
    /// <inheritdoc/>
    public IReadOnlyList<IUpnpDevice> EmbeddedDevices => [];
    /// <inheritdoc/>
    public IReadOnlyList<DeviceIcon> Icons { get; init; } = [];

    /// <summary>Stops listening to the control.</summary>
    public void Dispose()
    {
        foreach (var service in Services.OfType<IDisposable>()) service.Dispose();
    }
}
