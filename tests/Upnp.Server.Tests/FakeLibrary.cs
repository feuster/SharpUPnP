using System.Text;
using Upnp.Core;
using Upnp.WebServer;

namespace Upnp.Server.Tests;

/// <summary>A root with one folder and three songs; URIs are relative, as a library returns them.</summary>
internal sealed class FakeLibrary : IContentLibrary
{
    public static readonly DidlContainer Root = new("0", "-1", "root", "object.container", 1, true);
    public static readonly DidlContainer Music = new("m", "0", "Music", "object.container.storageFolder", 3, true);

    public static readonly IReadOnlyList<DidlItem> Songs = [.. new[] { "B", "a", "C" }.Select((title, i) =>
        new DidlItem($"s{i}", "m", title, "object.item.audioItem.musicTrack",
            [new(new($"media/r{i}", UriKind.Relative), new("http-get", "*", "audio/mpeg", "*"), 10,
                TimeSpan.FromSeconds(5))])
        {
            Artist = "Artist",
            Album = "Album",
            AlbumArtUri = new($"art/r{i}", UriKind.Relative),
        })];

    public IReadOnlyList<SortField> LastSort { get; private set; } = [];
    public (int Start, int Count) LastPage { get; private set; }
    public IReadOnlyList<DidlItem>? Huge { get; set; }

    public ValueTask<DidlObject?> GetAsync(string objectId, CancellationToken ct) =>
        ValueTask.FromResult(new DidlObject[] { Root, Music }.Concat(Songs).FirstOrDefault(o => o.Id == objectId));

    public ValueTask<BrowseResult> GetChildrenAsync(string containerId, int start, int count,
        IReadOnlyList<SortField> sort, CancellationToken ct)
    {
        LastSort = sort;
        LastPage = (start, count);
        IReadOnlyList<DidlObject> all = containerId == "0" ? [Music] : [.. Huge ?? Songs];
        return ValueTask.FromResult(new BrowseResult([.. all.Skip(start).Take(count)], all.Count));
    }

    public ValueTask<BrowseResult> SearchAsync(string containerId, SearchCriteria criteria, int start, int count,
        IReadOnlyList<SortField> sort, CancellationToken ct)
    {
        List<DidlObject> found = [.. Songs.Where(criteria.Matches)];
        return ValueTask.FromResult(new BrowseResult([.. found.Skip(start).Take(count)], found.Count));
    }

    public ValueTask<MediaResource?> OpenMediaAsync(string resourceId, CancellationToken ct) =>
        ValueTask.FromResult(resourceId == "r0"
            ? new MediaResource(new MemoryStream(Encoding.ASCII.GetBytes("0123456789")), "audio/mpeg")
            : null);

    public ValueTask<MediaResource?> OpenArtAsync(string resourceId, CancellationToken ct) =>
        ValueTask.FromResult(resourceId == "r0"
            ? new MediaResource(new MemoryStream([1, 2, 3]), "image/jpeg")
            : null);

    public IReadOnlyList<string> MimeTypes => ["audio/mpeg", "image/jpeg"];
    public uint SystemUpdateId { get; private set; } = 100;
    public event EventHandler? Changed;

    public void Change()
    {
        SystemUpdateId++;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
