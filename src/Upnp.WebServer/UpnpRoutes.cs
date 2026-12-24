using System.Net;

namespace Upnp.WebServer;

/// <summary>What is served below one base path: one hosted device or one callback listener.</summary>
/// <param name="BasePath">Path prefix, "" for the root. Surrounding slashes are ignored.</param>
/// <param name="Descriptions">Serves description.xml and scpd/.</param>
/// <param name="Actions">Serves control/.</param>
/// <param name="Subscriptions">Serves event/.</param>
/// <param name="Notifications">Serves callback/.</param>
/// <param name="Media">Serves media/.</param>
/// <param name="Art">Serves art/.</param>
/// <param name="Web">Serves web/; "/" then leads there.</param>
/// <param name="Icons">Serves icon/.</param>
public sealed record UpnpRoutes(string BasePath, IDescriptionProvider? Descriptions = null,
    ISoapActionHandler? Actions = null, IEventSubscriptionHandler? Subscriptions = null,
    IEventNotificationSink? Notifications = null, IMediaResourceProvider? Media = null,
    IMediaResourceProvider? Art = null, IWebContentProvider? Web = null, IMediaResourceProvider? Icons = null);

/// <summary>Supplies device and service descriptions.</summary>
public interface IDescriptionProvider
{
    /// <summary>Gets a description.</summary>
    /// <param name="path">"description.xml" or "scpd/{service}.xml".</param>
    /// <param name="localAddress">The local address the request arrived on.</param>
    /// <param name="xml">The document.</param>
    bool TryGet(string path, IPAddress localAddress, out ReadOnlyMemory<byte> xml);
}
