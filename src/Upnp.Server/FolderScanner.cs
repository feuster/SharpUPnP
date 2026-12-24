using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Upnp.Core;
using Upnp.WebServer;

namespace Upnp.Server;

/// <summary>A file that may be opened: it lies below a root and was found by a scan.</summary>
internal sealed record SharedFile(string Root, string Path, string MimeType)
{
    /// <summary>The picture inside the file is meant, not the file.</summary>
    public bool Embedded { get; init; }
}

/// <summary>The result of one scan. Never changed afterwards.</summary>
internal sealed class Snapshot
{
    public Dictionary<string, DidlObject> Objects { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, List<DidlObject>> Children { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, SharedFile> Media { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, SharedFile> Art { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, (long Size, DateTime Written, MediaMetadata Metadata)> Files { get; } =
        new(StringComparer.Ordinal);

    /// <summary>Differs when any file does.</summary>
    public string Fingerprint { get; set; } = "";
}

/// <summary>Reads the folders into a tree: Folders, Artists, Albums.</summary>
internal sealed class FolderScanner(IReadOnlyList<string> roots, ILogger logger, MetadataCache? cache = null,
    TimeSpan cacheInterval = default, IMediaProbe? probe = null)
{
    private const int MaxDepth = 32;
    private const string Song = "object.item.audioItem.musicTrack";

    private Snapshot _previous = new();
    private Snapshot _next = new();
    private readonly List<DidlItem> _songs = [];
    private readonly Dictionary<string, string> _albumArtists = new(StringComparer.Ordinal);

    public Snapshot Scan(Snapshot previous, CancellationToken ct)
    {
        try
        {
            return ScanAll(previous, ct);
        }
        finally
        {
            // The old index must not stay in memory until the next scan.
            _previous = new();
            _next = new();
            _songs.Clear();
            _albumArtists.Clear();
        }
    }

    private Snapshot ScanAll(Snapshot previous, CancellationToken ct)
    {
        _previous = previous;
        _next = new();

        var top = Container("0", "-1", "root", "object.container");
        var folders = Container("folders", "0", "Folders", "object.container.storageFolder");
        var artists = Container("artists", "0", "Artists", "object.container.storageFolder");
        var albums = Container("albums", "0", "Albums", "object.container.storageFolder");

        foreach (var root in roots.Select(Path.GetFullPath).Distinct())
        {
            var directory = new DirectoryInfo(root);
            if (!directory.Exists)
            {
                logger.LogWarning("Media folder {Folder} does not exist", root);
                continue;
            }
            var name = directory.Name.TrimEnd(Path.DirectorySeparatorChar);
            try
            {
                if (Folder(root, directory, folders.Id, name, 0, ct) is { } found) Add(folders.Id, found);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning(e, "{Path} cannot be read", root);
            }
        }

        Group(artists, "artist", "object.container.person.musicArtist", i => i.Artist);
        // Two albums of one title are told apart by their album artist. Without one they stay together, or the
        // tracks of a compilation would end up in an album each.
        Group(albums, "album", "object.container.album.musicAlbum", i => i.Album,
            i => _albumArtists.GetValueOrDefault(i.Id));
        foreach (var container in new[] { folders, artists, albums }) Add(top.Id, container);

        foreach (var list in _next.Children.Values) list.Sort(NaturalOrder);
        // Folders, Artists, Albums in this order, not by name.
        _next.Children["0"] = [_next.Objects["folders"], _next.Objects["artists"], _next.Objects["albums"]];
        foreach (var (id, list) in _next.Children)
            _next.Objects[id] = (DidlContainer)_next.Objects[id] with { ChildCount = list.Count };
        foreach (var list in _next.Children.Values)
            for (var i = 0; i < list.Count; i++) list[i] = _next.Objects[list[i].Id];

        _next.Fingerprint = Hash(string.Join('\n', _next.Files
            .Select(f => $"{f.Key}|{f.Value.Size}|{f.Value.Written.Ticks}|{f.Value.Metadata.Failed}").Order(StringComparer.Ordinal)));
        return _next;
    }

    private DidlContainer Container(string id, string parent, string title, string upnpClass)
    {
        var container = new DidlContainer(id, parent, title, upnpClass, 0, Searchable: true);
        _next.Objects[id] = container;
        _next.Children[id] = [];
        return container;
    }

    private void Add(string parent, DidlObject child) => _next.Children[parent].Add(child);

    // Null for a folder without any media.
    private DidlContainer? Folder(string root, DirectoryInfo directory, string parent, string title, int depth,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var id = Hash($"folder|{root}|{Relative(root, directory.FullName)}");
        List<FileSystemInfo> entries;
        try
        {
            entries = [.. directory.EnumerateFileSystemInfos()];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(e, "Folder {Folder} cannot be read", directory.FullName);
            return null;
        }

        var container = Container(id, parent, title, "object.container.storageFolder");
        var covers = entries.OfType<FileInfo>().Where(f => f.LinkTarget is null
            && f.Name.ToLowerInvariant() is "cover.jpg" or "folder.jpg").ToList();
        var cover = covers.FirstOrDefault(f => f.Name.StartsWith("cover", StringComparison.OrdinalIgnoreCase))
            ?? covers.FirstOrDefault();
        // A new or replaced cover is a change too.
        try
        {
            if (cover is not null) _next.Files[cover.FullName] = (cover.Length, cover.LastWriteTimeUtc, new());
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "{Path} cannot be read", cover!.FullName);
            cover = null;
        }

        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                // Links could lead anywhere, so none is followed.
                if (entry.LinkTarget is not null
                    || (entry.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                if (entry is DirectoryInfo child)
                {
                    if (depth < MaxDepth && Folder(root, child, id, child.Name, depth + 1, ct) is { } found)
                        Add(id, found);
                }
                else if (entry is FileInfo file && MediaFormats.TryGet(file.Name, out var format)
                    && !covers.Contains(file))
                {
                    var item = Item(root, file, id, format.Mime, cover);
                    Add(id, item);
                    if (item.UpnpClass == Song) _songs.Add(item);
                }
            }
            // Whatever one entry does, the others are still published.
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning(e, "{Path} cannot be read", entry.FullName);
            }
        }

        if (_next.Children[id].Count > 0) return container;
        _next.Objects.Remove(id);
        _next.Children.Remove(id);
        return null;
    }

    private DidlItem Item(string root, FileInfo file, string parent, string mime, FileInfo? cover)
    {
        var (size, written) = (file.Length, file.LastWriteTimeUtc);
        var metadata = _previous.Files.TryGetValue(file.FullName, out var known)
            && known.Size == size && known.Written == written && !known.Metadata.Failed
                ? known.Metadata
                : cache?.Find(file.FullName, size, written);
        if (metadata is null)
        {
            metadata = MediaMetadata.Read(file.FullName, mime, probe);
            if (!metadata.Failed) cache?.Add(new(file.FullName, size, written, metadata), cacheInterval);
        }
        _next.Files[file.FullName] = (size, written, metadata);
        mime = metadata.Mime ?? mime;
        var kind = MediaFormats.KindOf(mime);
        // Once per file, not at every rescan.
        if (metadata.Failed && !(known.Metadata?.Failed ?? false))
            logger.LogWarning("The tags of {Path} cannot be read", file.FullName);

        var key = Hash($"file|{root}|{Relative(root, file.FullName)}");
        var resourceId = key + file.Extension.ToLowerInvariant();
        _next.Media[resourceId] = new(root, file.FullName, mime);

        SharedFile? art = null;
        if (metadata.HasPicture) art = new(root, file.FullName, mime) { Embedded = true };
        else if (kind == MediaKind.Audio && cover is not null) art = new(root, cover.FullName, "image/jpeg");
        if (art is not null) _next.Art[key] = art;

        var resource = new DidlResource(new($"media/{resourceId}", UriKind.Relative),
            new("http-get", "*", mime, DlnaHeaders.ContentFeatures(mime)), size, metadata.Duration)
        {
            Resolution = metadata.Resolution,
        };
        var item = new DidlItem(key, parent, metadata.Title ?? Path.GetFileNameWithoutExtension(file.Name),
            kind switch
            {
                MediaKind.Audio => Song,
                MediaKind.Video => "object.item.videoItem",
                _ => "object.item.imageItem.photo",
            }, [resource])
        {
            Artist = metadata.Artist,
            Creator = metadata.Artist,
            Album = metadata.Album,
            Genre = metadata.Genre,
            Date = metadata.Date,
            OriginalTrackNumber = metadata.Track,
            AlbumArtUri = art is null ? null : new($"art/{key}", UriKind.Relative),
        };
        _next.Objects[key] = item;
        if (metadata.AlbumArtist is { } albumArtist) _albumArtists[key] = albumArtist;
        return item;
    }

    private void Group(DidlContainer parent, string kind, string upnpClass, Func<DidlItem, string?> key,
        Func<DidlItem, string?>? by = null)
    {
        foreach (var group in _songs.Where(s => key(s) is not null)
            .GroupBy(s => (Name: key(s)!.ToUpperInvariant(), By: by?.Invoke(s)?.ToUpperInvariant())))
        {
            var suffix = group.Key.By is { } other ? $"|{other}" : "";
            var container = Container(Hash($"{kind}|{group.Key.Name}{suffix}"), parent.Id, key(group.First())!,
                upnpClass);
            Add(parent.Id, container);
            foreach (var song in group)
            {
                // The same file under another parent needs an id of its own.
                var copy = song with { Id = Hash($"{container.Id}|{song.Id}"), ParentId = container.Id };
                _next.Objects[copy.Id] = copy;
                Add(container.Id, copy);
            }
        }
    }

    // One key for all, or the order would depend on how the list was before: folders, album, track, title.
    private static int NaturalOrder(DidlObject a, DidlObject b)
    {
        var result = (a is DidlItem).CompareTo(b is DidlItem);
        if (result == 0 && a is DidlItem)
        {
            result = StringComparer.OrdinalIgnoreCase.Compare(a.Album ?? "", b.Album ?? "");
            if (result == 0) result = Nullable.Compare(a.OriginalTrackNumber, b.OriginalTrackNumber);
        }
        return result != 0 ? result : StringComparer.OrdinalIgnoreCase.Compare(a.Title, b.Title);
    }

    private static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    // Stable across restarts, and says nothing about the path.
    internal static string Hash(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Bytes(text)).AsSpan(0, 16));

    private static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);

    // A Windows name may hold half a surrogate pair, which UTF-8 would turn into the same U+FFFD for all.
    private static byte[] Bytes(string text)
    {
        try
        {
            return Strict.GetBytes(text);
        }
        catch (EncoderFallbackException)
        {
            // The code units as they are: Encoding.Unicode would replace the halves too.
            return MemoryMarshal.AsBytes(text.AsSpan()).ToArray();
        }
    }
}
