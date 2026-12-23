namespace Upnp.Core;

/// <summary>An entry of a content directory.</summary>
/// <param name="Id">Object ID.</param>
/// <param name="ParentId">ID of the containing object.</param>
/// <param name="Title">dc:title.</param>
/// <param name="UpnpClass">upnp:class.</param>
public abstract record DidlObject(string Id, string ParentId, string Title, string UpnpClass)
{
    /// <summary>dc:creator.</summary>
    public string? Creator { get; init; }
    /// <summary>First upnp:artist.</summary>
    public string? Artist { get; init; }
    /// <summary>upnp:album.</summary>
    public string? Album { get; init; }
    /// <summary>upnp:genre.</summary>
    public string? Genre { get; init; }
    /// <summary>dc:date as sent.</summary>
    public string? Date { get; init; }
    /// <summary>upnp:originalTrackNumber.</summary>
    public int? OriginalTrackNumber { get; init; }
    /// <summary>upnp:albumArtURI.</summary>
    public Uri? AlbumArtUri { get; init; }
}

/// <summary>A folder, album or other container.</summary>
/// <param name="Id">Object ID.</param>
/// <param name="ParentId">ID of the containing object.</param>
/// <param name="Title">dc:title.</param>
/// <param name="UpnpClass">upnp:class.</param>
/// <param name="ChildCount">Number of direct children, when known.</param>
/// <param name="Searchable">Whether Search works below this container.</param>
public sealed record DidlContainer(string Id, string ParentId, string Title, string UpnpClass,
    int? ChildCount = null, bool Searchable = false) : DidlObject(Id, ParentId, Title, UpnpClass);

/// <summary>A playable or viewable item.</summary>
/// <param name="Id">Object ID.</param>
/// <param name="ParentId">ID of the containing object.</param>
/// <param name="Title">dc:title.</param>
/// <param name="UpnpClass">upnp:class.</param>
/// <param name="Resources">Ways to fetch the content.</param>
public sealed record DidlItem(string Id, string ParentId, string Title, string UpnpClass,
    IReadOnlyList<DidlResource> Resources) : DidlObject(Id, ParentId, Title, UpnpClass);

/// <summary>A res element.</summary>
/// <param name="Uri">Where the content is.</param>
/// <param name="ProtocolInfo">Protocol and format.</param>
/// <param name="Size">Size in bytes.</param>
/// <param name="Duration">Play time.</param>
public sealed record DidlResource(Uri Uri, ProtocolInfo ProtocolInfo, long? Size = null, TimeSpan? Duration = null)
{
    /// <summary>Pixel size, "WxH".</summary>
    public string? Resolution { get; init; }
}
