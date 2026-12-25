using Upnp.Core;
using Upnp.WebServer;

namespace Upnp.Server;

/// <summary>A page of a container or of a search result.</summary>
/// <param name="Objects">The objects of the page.</param>
/// <param name="TotalMatches">How many there are in all.</param>
public sealed record BrowseResult(IReadOnlyList<DidlObject> Objects, int TotalMatches);

/// <summary>One part of a sort order.</summary>
/// <param name="Property">For example "dc:title".</param>
/// <param name="Descending">Largest first.</param>
public sealed record SortField(string Property, bool Descending);

/// <summary>A library that keeps itself up to date while the server runs.</summary>
public interface IRefreshingLibrary : IContentLibrary
{
    /// <summary>Keeps the content current until cancelled.</summary>
    Task RunAsync(CancellationToken ct);
}

/// <summary>What a media server offers. Implement it to publish something other than folders.</summary>
/// <remarks>Object "0" is the root and its parent is "-1". Resource and artwork URIs may be relative
/// ("media/{id}", "art/{id}"); they are then resolved against the server's address.</remarks>
public interface IContentLibrary
{
    /// <summary>One object, or null when there is none with this id.</summary>
    ValueTask<DidlObject?> GetAsync(string objectId, CancellationToken ct);

    /// <summary>The children of a container that exists.</summary>
    /// <param name="containerId">A container.</param>
    /// <param name="start">How many to skip.</param>
    /// <param name="count">How many to return at most.</param>
    /// <param name="sort">Empty for the natural order.</param>
    /// <param name="ct">The client left.</param>
    ValueTask<BrowseResult> GetChildrenAsync(string containerId, int start, int count, IReadOnlyList<SortField> sort,
        CancellationToken ct);

    /// <summary>The objects anywhere below a container that match.</summary>
    ValueTask<BrowseResult> SearchAsync(string containerId, SearchCriteria criteria, int start, int count,
        IReadOnlyList<SortField> sort, CancellationToken ct);

    /// <summary>Opens the content behind "media/{id}", or returns null.</summary>
    ValueTask<MediaResource?> OpenMediaAsync(string resourceId, CancellationToken ct);

    /// <summary>Opens the picture behind "art/{id}", or returns null.</summary>
    ValueTask<MediaResource?> OpenArtAsync(string resourceId, CancellationToken ct);

    /// <summary>The MIME types the library can deliver.</summary>
    IReadOnlyList<string> MimeTypes { get; }

    /// <summary>Changes whenever the content does, also across restarts.</summary>
    uint SystemUpdateId { get; }

    /// <summary>Raised after the content changed.</summary>
    event EventHandler? Changed;
}

/// <summary>The disk behind the objects of a library, for changes through the web interface.</summary>
internal interface IFileLibrary
{
    string? FolderPath(string containerId);
    string? FilePath(string objectId);
}

/// <summary>How far a library is with reading its content, for the web interface.</summary>
internal interface IScanProgress
{
    ScanProgress Progress { get; }
}

internal readonly record struct ScanProgress(bool Scanning, bool Listing, int Files, int? Total, uint Update);
