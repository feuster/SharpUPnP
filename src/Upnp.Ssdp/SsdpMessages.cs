using System.Net;
using Upnp.Core;

namespace Upnp.Ssdp;

/// <summary>Settings of the SSDP sockets.</summary>
public sealed record SsdpOptions
{
    /// <summary>TTL of multicast datagrams.</summary>
    public int Ttl { get; init; } = 2;
}

/// <summary>An answer to a search.</summary>
/// <param name="Usn">Unique service name.</param>
/// <param name="SearchTarget">The ST header.</param>
/// <param name="Location">Description URL, checked to be HTTP in the receiving subnet.</param>
/// <param name="MaxAge">How long the answer is valid.</param>
/// <param name="Server">SERVER header.</param>
/// <param name="BootId">BOOTID.UPNP.ORG.</param>
/// <param name="Source">Who sent it.</param>
/// <param name="Interface">Where it arrived.</param>
public sealed record SsdpMessage(UniqueServiceName Usn, string SearchTarget, Uri Location, TimeSpan? MaxAge,
    string? Server, int? BootId, IPEndPoint Source, LocalEndpointInfo Interface);

/// <summary>Kind of an announcement.</summary>
public enum SsdpNotificationKind
{
    /// <summary>ssdp:alive.</summary>
    Alive,
    /// <summary>ssdp:byebye.</summary>
    ByeBye,
    /// <summary>ssdp:update.</summary>
    Update,
}

/// <summary>An announcement of a device or service.</summary>
/// <param name="Kind">Alive, byebye or update.</param>
/// <param name="Usn">Unique service name.</param>
/// <param name="NotificationType">The NT header.</param>
/// <param name="Location">Description URL; null for byebye.</param>
/// <param name="MaxAge">How long it is valid.</param>
/// <param name="BootId">BOOTID.UPNP.ORG.</param>
/// <param name="Source">Who sent it.</param>
/// <param name="Interface">Where it arrived.</param>
public sealed record SsdpNotification(SsdpNotificationKind Kind, UniqueServiceName Usn, string NotificationType,
    Uri? Location, TimeSpan? MaxAge, int? BootId, IPEndPoint Source, LocalEndpointInfo Interface);
