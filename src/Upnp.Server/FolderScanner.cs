using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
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

    /// <summary>The containers that are folders of the disk, and where.</summary>
    public Dictionary<string, string> Folders { get; } = new(StringComparer.Ordinal);

    /// <summary>The containers that are playlists, and their files.</summary>
    public Dictionary<string, string> Playlists { get; } = new(StringComparer.Ordinal);

    /// <summary>Differs when any file does, or the folders shown.</summary>
    public string Fingerprint { get; set; } = "";
}

/// <summary>What is still to do, folder by folder in the order found; the opened folder and what is below it
/// go first.</summary>
internal sealed class FolderQueue<T>
{
    private readonly Dictionary<string, Queue<T>> _pending = new(StringComparer.Ordinal);
    private readonly List<string> _order = [];
    private int _first;
    private string? _current, _focus;

    public void Add(string folder, T item)
    {
        if (!_pending.TryGetValue(folder, out var items))
        {
            _pending[folder] = items = new();
            _order.Add(folder);
        }
        items.Enqueue(item);
    }

    public bool TryTake(string? focus, [MaybeNullWhen(false)] out T item, out string folder)
    {
        if (focus != _focus || _current is null || !Waits(_current))
        {
            _focus = focus;
            _current = focus is null ? null : Waits(focus) ? focus : Below(focus);
            if (_current is null)
            {
                while (_first < _order.Count && !Waits(_order[_first])) _first++;
                _current = _first < _order.Count ? _order[_first] : null;
            }
        }
        folder = _current ?? "";
        item = default;
        return _current is not null && _pending[_current].TryDequeue(out item);
    }

    public bool Waits(string folder) => _pending.TryGetValue(folder, out var items) && items.Count > 0;

    private string? Below(string focus)
    {
        var start = Path.EndsInDirectorySeparator(focus) ? focus : focus + Path.DirectorySeparatorChar;
        return _order.Skip(_first).FirstOrDefault(f => f.StartsWith(start, StringComparison.Ordinal) && Waits(f));
    }
}

/// <summary>Reads the folders into a tree: Folders, Artists, Albums. First what is there, by name, then what the
/// files say about themselves.</summary>
internal sealed partial class FolderScanner(IReadOnlyList<string> roots, ILogger logger, MetadataCache? cache = null,
    TimeSpan cacheInterval = default, IMediaProbe? probe = null)
{
    private const int MaxDepth = 32;
    private const string Song = "object.item.audioItem.musicTrack";
    private const string Playlist = "object.container.playlistContainer";
    private const string HlsType = "application/vnd.apple.mpegurl";
    private readonly List<(string Id, FileInfo File)> _playlists = [];

    // How soon after each other the opened folder may be shown anew.
    private static readonly TimeSpan FocusGap = TimeSpan.FromSeconds(3);

    private Snapshot _next = new();
    // What is on the disk, and what the files read so far say.
    private readonly Dictionary<string, List<FileSystemInfo>> _listing = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MediaMetadata> _known = new(StringComparer.Ordinal);
    private readonly List<DidlItem> _songs = [];
    private readonly Dictionary<string, string> _albumArtists = new(StringComparer.Ordinal);
    private Action<Snapshot>? _interim;
    private TimeSpan _interimEvery;
    private long _shown;
    private int _found, _read;
    private volatile bool _looking;
    private volatile string? _focus;

    /// <summary>The folder someone looks at: it is read before the others.</summary>
    public string? Focus
    {
        set => _focus = value;
    }

    /// <summary>Whether the folders are still being looked through, so that <see cref="Found"/> grows.</summary>
    public bool Looking => _looking;

    /// <summary>The media files there are.</summary>
    public int Found => Volatile.Read(ref _found);

    /// <summary>How many of them have been read.</summary>
    public int Read => Volatile.Read(ref _read);

    /// <summary>Reads the folders. <paramref name="interim"/> is given what there is, every so often.</summary>
    public Snapshot Scan(Snapshot previous, CancellationToken ct, Action<Snapshot>? interim = null,
        TimeSpan every = default)
    {
        (_interim, _interimEvery, _shown) = (interim, every, Stopwatch.GetTimestamp());
        Volatile.Write(ref _found, 0);
        Volatile.Write(ref _read, 0);
        try
        {
            var unread = new FolderQueue<(FileInfo File, string Mime, bool Failed)>();
            _looking = true;
            List(previous, unread, ct);
            _looking = false;
            Publish(TimeSpan.Zero, ct);
            ReadTags(unread, ct);
            return Build(complete: true, ct);
        }
        finally
        {
            // The old index must not stay in memory until the next scan.
            _next = new();
            _listing.Clear();
            _known.Clear();
            _songs.Clear();
            _playlists.Clear();
            _albumArtists.Clear();
            _looking = false;
            _interim = null;
        }
    }

    private static bool IsLink(FileSystemInfo entry) =>
        // Asking for the target opens the file, so only where there can be one.
        (entry.Attributes & FileAttributes.ReparsePoint) != 0 && entry.LinkTarget is not null;

    // Links could lead anywhere, so none is followed.
    internal static bool Skipped(FileSystemInfo entry) =>
        (entry.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 || IsLink(entry);

    private static bool IsCover(string name) => name.ToLowerInvariant() is "cover.jpg" or "folder.jpg";

    private IEnumerable<string> Roots => roots.Select(Path.GetFullPath).Distinct();

    // Which files there are: names, sizes and times only.
    private void List(Snapshot previous, FolderQueue<(FileInfo, string, bool)> unread, CancellationToken ct)
    {
        var folders = new FolderQueue<(DirectoryInfo Folder, int Depth)>();
        foreach (var root in Roots)
        {
            var directory = new DirectoryInfo(root);
            if (directory.Exists) folders.Add(directory.FullName, (directory, 0));
            else logger.LogWarning("Media folder {Folder} does not exist", root);
        }

        while (folders.TryTake(_focus, out var next, out _))
        {
            ct.ThrowIfCancellationRequested();
            var entries = new List<FileSystemInfo>();
            try
            {
                foreach (var entry in next.Folder.EnumerateFileSystemInfos())
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        if (Skipped(entry)) continue;
                        entries.Add(entry);
                        if (entry is DirectoryInfo child)
                        {
                            if (next.Depth < MaxDepth) folders.Add(child.FullName, (child, next.Depth + 1));
                        }
                        else if (entry is FileInfo file && !Playlists.IsPlaylist(file.Name) && !IsCover(file.Name)
                            && MediaFormats.TryGet(file.Name, out var format))
                        {
                            Note(previous, next.Folder.FullName, file, format.Mime, unread);
                        }
                    }
                    // Whatever one entry does, the others are still published.
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        logger.LogWarning(e, "{Path} cannot be read", entry.FullName);
                        entries.Remove(entry);
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(e, "Folder {Folder} cannot be read", next.Folder.FullName);
                continue;
            }
            _listing[next.Folder.FullName] = entries;
            Publish(_interimEvery, ct);
        }
    }

    // What is known of a file need not be read again.
    private void Note(Snapshot previous, string folder, FileInfo file, string mime,
        FolderQueue<(FileInfo, string, bool)> unread)
    {
        var (size, written) = (file.Length, file.LastWriteTimeUtc);
        var old = previous.Files.TryGetValue(file.FullName, out var known);
        var metadata = old && known.Size == size && known.Written == written && !known.Metadata.Failed
            ? known.Metadata
            : cache?.Find(file.FullName, size, written);
        Interlocked.Increment(ref _found);
        if (metadata is null)
        {
            unread.Add(folder, (file, mime, old && known.Metadata.Failed));
            return;
        }
        _known[file.FullName] = metadata;
        Interlocked.Increment(ref _read);
    }

    private void ReadTags(FolderQueue<(FileInfo File, string Mime, bool Failed)> unread, CancellationToken ct)
    {
        while (unread.TryTake(_focus, out var next, out var folder))
        {
            ct.ThrowIfCancellationRequested();
            var (file, mime, failed) = next;
            try
            {
                // Hours may have passed since it was listed; one that has gone is listed no more.
                file.Refresh();
                if (!file.Exists)
                {
                    _listing[folder].Remove(file);
                    Interlocked.Decrement(ref _found);
                    continue;
                }
                var metadata = MediaMetadata.Read(file.FullName, mime, probe);
                _known[file.FullName] = metadata;
                if (!metadata.Failed)
                    cache?.Add(new(file.FullName, file.Length, file.LastWriteTimeUtc, metadata), cacheInterval);
                // Once per file, not at every rescan.
                else if (!failed) logger.LogWarning("The tags of {Path} cannot be read", file.FullName);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning(e, "{Path} cannot be read", file.FullName);
            }
            Interlocked.Increment(ref _read);
            // What someone waits for is shown as soon as it is complete.
            Publish(folder == _focus && !unread.Waits(folder) && FocusGap < _interimEvery ? FocusGap : _interimEvery,
                ct);
        }
    }

    private void Publish(TimeSpan after, CancellationToken ct)
    {
        if (_interim is null || Stopwatch.GetElapsedTime(_shown) < after) return;
        var snapshot = Build(complete: false, ct);
        if (snapshot.Media.Count > 0) _interim(snapshot);
        _shown = Stopwatch.GetTimestamp();
    }

    // The tree of what has been listed. Playlists name files of any folder: while folders are still being listed,
    // theirs may be short of entries, but radio and TV lists are whole from the start.
    private Snapshot Build(bool complete, CancellationToken ct)
    {
        _next = new();
        _songs.Clear();
        _playlists.Clear();
        _albumArtists.Clear();

        var folders = Container("folders", "0", "Folders", "object.container.storageFolder");
        Container("0", "-1", "root", "object.container");
        Container("artists", "0", "Artists", "object.container.storageFolder");
        Container("albums", "0", "Albums", "object.container.storageFolder");

        foreach (var root in Roots)
        {
            var directory = new DirectoryInfo(root);
            var name = directory.Name.TrimEnd(Path.DirectorySeparatorChar);
            if (Folder(root, directory, folders.Id, name, ct) is { } found) Add(folders.Id, found);
        }

        // Only now: an entry may name a file of any folder.
        FillPlaylists(complete, ct);
        Finish();
        return _next;
    }

    private void Finish()
    {
        var top = (DidlContainer)_next.Objects["0"];
        var folders = (DidlContainer)_next.Objects["folders"];
        var artists = (DidlContainer)_next.Objects["artists"];
        var albums = (DidlContainer)_next.Objects["albums"];

        Group(artists, "artist", "object.container.person.musicArtist", i => i.Artist);
        // Two albums of one title are told apart by their album artist. Without one they stay together, or the
        // tracks of a compilation would end up in an album each.
        Group(albums, "album", "object.container.album.musicAlbum", i => i.Album,
            i => _albumArtists.GetValueOrDefault(i.Id));
        foreach (var container in new[] { folders, artists, albums }) Add(top.Id, container);

        // A playlist keeps its own order.
        foreach (var (id, list) in _next.Children)
            if (((DidlContainer)_next.Objects[id]).UpnpClass != Playlist) list.Sort(NaturalOrder);
        // Folders, Artists, Albums in this order, not by name.
        _next.Children["0"] = [_next.Objects["folders"], _next.Objects["artists"], _next.Objects["albums"]];
        foreach (var (id, list) in _next.Children)
            _next.Objects[id] = (DidlContainer)_next.Objects[id] with { ChildCount = list.Count };
        foreach (var list in _next.Children.Values)
            for (var i = 0; i < list.Count; i++) list[i] = _next.Objects[list[i].Id];

        _next.Fingerprint = Fingerprint(_next);
    }

    private static string Fingerprint(Snapshot snapshot) => Hash(string.Join('\n', snapshot.Files
        .Select(f => $"{f.Key}|{f.Value.Size}|{f.Value.Written.Ticks}|{f.Value.Metadata.Failed}")
        // An empty media folder holds no file and is shown all the same.
        .Concat(snapshot.Folders.Values).Order(StringComparer.Ordinal)));

    private DidlContainer Container(string id, string parent, string title, string upnpClass)
    {
        var container = new DidlContainer(id, parent, title, upnpClass, 0, Searchable: true);
        _next.Objects[id] = container;
        _next.Children[id] = [];
        return container;
    }

    private void Add(string parent, DidlObject child) => _next.Children[parent].Add(child);

    // Null for a folder without any media; a media folder of its own is always there, to put files into.
    private DidlContainer? Folder(string root, DirectoryInfo directory, string parent, string title,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!_listing.TryGetValue(directory.FullName, out var entries)) return null;
        var id = Hash($"folder|{root}|{Relative(root, directory.FullName)}");
        var container = Container(id, parent, title, "object.container.storageFolder");
        _next.Folders[id] = directory.FullName;

        var covers = entries.OfType<FileInfo>().Where(f => IsCover(f.Name)).ToList();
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
            try
            {
                if (entry is FileInfo list && Playlists.IsPlaylist(list.Name))
                {
                    var playlist = Container(Hash($"playlist|{root}|{Relative(root, list.FullName)}"), id,
                        Path.GetFileNameWithoutExtension(list.Name), Playlist);
                    // A changed playlist is a change too.
                    _next.Files[list.FullName] = (list.Length, list.LastWriteTimeUtc, new());
                    Add(id, playlist);
                    _next.Playlists[playlist.Id] = list.FullName;
                    _playlists.Add((playlist.Id, list));
                }
                else if (entry is DirectoryInfo child)
                {
                    if (Folder(root, child, id, child.Name, ct) is { } found) Add(id, found);
                }
                else if (entry is FileInfo file && !IsCover(file.Name)
                    && MediaFormats.TryGet(file.Name, out var format))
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

        if (_next.Children[id].Count > 0 || parent == "folders") return container;
        _next.Objects.Remove(id);
        _next.Children.Remove(id);
        _next.Folders.Remove(id);
        return null;
    }

    private void FillPlaylists(bool complete, CancellationToken ct)
    {
        if (_playlists.Count == 0) return;
        // The files the scan found are all a playlist can name: nothing else is looked for on the disk.
        var found = new Dictionary<string, DidlItem>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var file in _next.Media.Values)
            if (_next.Objects.GetValueOrDefault(Hash($"file|{file.Root}|{Relative(file.Root, file.Path)}")) is DidlItem item)
                found[file.Path] = item;

        foreach (var (id, file) in _playlists)
        {
            ct.ThrowIfCancellationRequested();
            var missing = 0;
            try
            {
                var index = 0;
                DidlItem? Shared(string target) => Playlists.OtherReadings(target).Prepend(target)
                    .Select(t => LocalPath(t, file.DirectoryName!) is { } path ? found.GetValueOrDefault(path) : null)
                    .FirstOrDefault(item => item is not null);
                foreach (var entry in Playlists.Read(file))
                {
                    var key = $"{id}|{index++}";
                    var item = Remote(entry, id, key);
                    if (item is null && Shared(entry.Target) is { } known)
                        item = known with { Id = Hash($"{key}|{known.Id}"), ParentId = id };
                    if (item is null)
                    {
                        missing++;
                        continue;
                    }
                    _next.Objects[item.Id] = item;
                    Add(id, item);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(e, "{Path} cannot be read", file.FullName);
            }
            // Before the end a file may just not be listed yet.
            if (missing > 0 && complete)
                logger.LogWarning("{Count} entries of {Path} name nothing that is shared", missing, file.FullName);
            RemoveIfEmpty(id);
        }
    }

    // A playlist without entries is not shown, nor a folder that only held such.
    private void RemoveIfEmpty(string id)
    {
        while (_next.Children.TryGetValue(id, out var children) && children.Count == 0)
        {
            var parent = _next.Objects[id].ParentId;
            // The media folders themselves stay.
            if (parent is "0" or "folders") return;
            _next.Children[parent].RemoveAll(c => c.Id == id);
            _next.Children.Remove(id);
            _next.Objects.Remove(id);
            id = parent;
        }
    }

    private static DidlItem? Remote(PlaylistEntry entry, string parent, string key)
    {
        if (!Uri.TryCreate(entry.Target, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return null;
        var (mime, kind) = uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)
            ? (HlsType, MediaKind.Video)
            : MediaFormats.TryGet(uri.AbsolutePath, out var format) ? format
            // A radio station's address often says nothing; most send MP3.
            : ("audio/mpeg", MediaKind.Audio);
        var upnpClass = kind switch
        {
            MediaKind.Audio => "object.item.audioItem.audioBroadcast",
            MediaKind.Video => "object.item.videoItem.videoBroadcast",
            _ => "object.item.imageItem.photo",
        };
        return new(Hash($"{key}|{uri.AbsoluteUri}"), parent, entry.Title ?? uri.Host, upnpClass,
            [new(uri, new("http-get", "*", mime, "*"))])
        {
            // Passed on like the address itself; the server does not fetch it.
            AlbumArtUri = Uri.TryCreate(entry.Logo, UriKind.Absolute, out var logo) && logo.Scheme is "http" or "https"
                ? logo : null,
        };
    }

    // Text work only. A share is refused before anything could ask the network about it.
    private static string? LocalPath(string target, string folder)
    {
        if (target.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(target, UriKind.Absolute, out var uri) || uri.IsUnc) return null;
            target = uri.LocalPath;
        }
        else if (target.Contains("://", StringComparison.Ordinal)) return null;
        target = target.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        if (target.StartsWith(new string(Path.DirectorySeparatorChar, 2), StringComparison.Ordinal)) return null;
        try
        {
            return Path.GetFullPath(target, folder);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private DidlItem Item(string root, FileInfo file, string parent, string mime, FileInfo? cover)
    {
        var (size, written) = (file.Length, file.LastWriteTimeUtc);
        // A file not read yet is shown by its name, and not counted as known.
        if (_known.TryGetValue(file.FullName, out var metadata))
            _next.Files[file.FullName] = (size, written, metadata);
        else metadata = new();
        mime = metadata.Mime ?? mime;
        var kind = MediaFormats.KindOf(mime);

        var key = Hash($"file|{root}|{Relative(root, file.FullName)}");
        var resourceId = key + file.Extension.ToLowerInvariant();
        _next.Media[resourceId] = new(root, file.FullName, mime);

        SharedFile? art = null;
        // One cover for all music of a folder, whatever the files carry themselves.
        if (kind == MediaKind.Audio && cover is not null) art = new(root, cover.FullName, "image/jpeg");
        else if (metadata.HasPicture) art = new(root, file.FullName, mime) { Embedded = true };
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
