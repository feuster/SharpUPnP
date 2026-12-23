using System.Globalization;
using Upnp.Core;

namespace Upnp.Controller;

/// <summary>One answer of Browse or Search.</summary>
/// <param name="Objects">The readable objects; broken ones are skipped.</param>
/// <param name="NumberReturned">How many the server sent. Page by this number, not by the object count.</param>
/// <param name="TotalMatches">How many there are, 0 when the server does not know.</param>
/// <param name="UpdateId">Changes with the content.</param>
public sealed record ContentPage(IReadOnlyList<DidlObject> Objects, int NumberReturned, int TotalMatches,
    uint UpdateId);

/// <summary>Reads the content of a media server.</summary>
public interface IContentDirectoryClient
{
    /// <summary>The children of a container; a count of 0 asks for all, a server may send fewer.</summary>
    Task<ContentPage> BrowseAsync(string containerId, int start, int count, CancellationToken ct);

    /// <summary>All children, asked for page by page.</summary>
    Task<IReadOnlyList<DidlObject>> BrowseAllAsync(string containerId, CancellationToken ct);

    /// <summary>The object itself, null when the answer holds none.</summary>
    Task<DidlObject?> GetAsync(string objectId, CancellationToken ct);

    /// <summary>Searches below a container.</summary>
    Task<ContentPage> SearchAsync(string containerId, string criteria, int start, int count, CancellationToken ct);
}

/// <inheritdoc/>
public sealed class ContentDirectoryClient(RemoteService service) : IContentDirectoryClient
{
    private const int PageSize = 200;
    // A server that never ends must not fill the memory.
    private const int MaxObjects = 100_000;

    /// <inheritdoc/>
    public Task<ContentPage> BrowseAsync(string containerId, int start, int count, CancellationToken ct) =>
        BrowseAsync(containerId, "BrowseDirectChildren", start, count, ct);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<DidlObject>> BrowseAllAsync(string containerId, CancellationToken ct)
    {
        var all = new List<DidlObject>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var start = 0; start < MaxObjects && all.Count < MaxObjects;)
        {
            var page = await BrowseAsync(containerId, start, PageSize, ct).ConfigureAwait(false);
            var before = all.Count;
            all.AddRange(page.Objects.Where(o => seen.Add(o.Id)).Take(MaxObjects - before));
            // Nothing new: the server does not page.
            if (page.Objects.Count > 0 && all.Count == before) break;
            if (page.NumberReturned <= 0) break;
            start += Math.Min(page.NumberReturned, MaxObjects);
            if (page.TotalMatches > 0 && start >= page.TotalMatches) break;
        }
        return all;
    }

    /// <inheritdoc/>
    public async Task<DidlObject?> GetAsync(string objectId, CancellationToken ct)
    {
        var page = await BrowseAsync(objectId, "BrowseMetadata", 0, 0, ct).ConfigureAwait(false);
        return page.Objects.Count > 0 ? page.Objects[0] : null;
    }

    /// <inheritdoc/>
    public async Task<ContentPage> SearchAsync(string containerId, string criteria, int start, int count,
        CancellationToken ct) => Page(await service.InvokeAsync("Search",
        [
            new("ContainerID", containerId), new("SearchCriteria", criteria), new("Filter", "*"),
            new("StartingIndex", Number(start)), new("RequestedCount", Number(count)), new("SortCriteria", ""),
        ], ct).ConfigureAwait(false));

    private async Task<ContentPage> BrowseAsync(string id, string flag, int start, int count, CancellationToken ct) =>
        Page(await service.InvokeAsync("Browse",
        [
            new("ObjectID", id), new("BrowseFlag", flag), new("Filter", "*"),
            new("StartingIndex", Number(start)), new("RequestedCount", Number(count)), new("SortCriteria", ""),
        ], ct).ConfigureAwait(false));

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static ContentPage Page(IReadOnlyDictionary<string, string> reply)
    {
        var objects = reply.GetValueOrDefault("Result") is { Length: > 0 } didl ? DidlLiteSerializer.Read(didl) : [];
        int Value(string name, int missing) =>
            int.TryParse(reply.GetValueOrDefault(name), NumberStyles.None, CultureInfo.InvariantCulture, out var v)
                ? v
                : missing;
        _ = uint.TryParse(reply.GetValueOrDefault("UpdateID"), NumberStyles.None, CultureInfo.InvariantCulture,
            out var update);
        return new(objects, Value("NumberReturned", objects.Count), Value("TotalMatches", 0), update);
    }
}
