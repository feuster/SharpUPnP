using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Upnp.Core;
using Upnp.WebServer;

namespace Upnp.Server;

/// <summary>Which folders to publish.</summary>
public sealed class FolderLibraryOptions
{
    /// <summary>The media folders. One that is missing is skipped until it appears.</summary>
    public IList<string> Folders { get; } = [];

    /// <summary>How often everything is read again, whether or not a change was noticed; zero for never.
    /// Changes made on a network share by another computer are only found this way.</summary>
    public TimeSpan RescanInterval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Where tags are kept across restarts, so that only new and changed files are read again.
    /// Holds paths and tags; null for no cache.</summary>
    public string? CacheFile { get; set; }

    /// <summary>Whether the preview pictures the web page asks for are kept in <see cref="PreviewFolder"/>.</summary>
    public bool SavePreviews { get; set; }

    /// <summary>Where saved preview pictures are; null for nowhere. Saved ones can be removed there also while
    /// <see cref="SavePreviews"/> is off.</summary>
    public string? PreviewFolder { get; set; }

    /// <summary>Asked for the duration and resolution the built-in readers miss; null for none.</summary>
    public IMediaProbe? Probe { get; set; }

    // How often a running scan shows what it has read, while there is nothing else to show.
    internal TimeSpan InterimInterval { get; set; } = TimeSpan.FromSeconds(30);

    // How often a running scan writes the cache.
    internal TimeSpan CacheInterval { get; set; } = TimeSpan.FromMinutes(1);

    // When a file that could not be read is tried again; doubles while the same files stay unreadable.
    internal TimeSpan FailedRetryInterval { get; set; } = TimeSpan.FromMinutes(5);

    // How often a missing folder is looked for.
    internal TimeSpan RetryInterval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>How long it must be quiet after a change before the folders are read.</summary>
    public TimeSpan Debounce { get; set; } = TimeSpan.FromSeconds(2);
}

/// <summary>Publishes folders of audio, video and images. The first scan shows the files by name once they are
/// listed, and their tags as they are read.</summary>
public sealed class FolderLibrary : IRefreshingLibrary, IScanProgress, IFileLibrary
{
    private readonly ILogger _logger;

    internal ILogger Logger => _logger;
    private readonly FolderScanner _scanner;
    private readonly MetadataCache? _cache;
    private int _scans, _watched;
    private readonly SemaphoreSlim _scan = new(1, 1);
    private volatile Snapshot _current;
    private volatile bool _scanning;
    // Guards what is published: scans and changes through the server both do.
    private readonly Lock _publish = new();
    // Folders changed through the server while a scan ran: its results may have listed them before.
    private readonly HashSet<string> _touched = new(StringComparer.Ordinal);
    // The media files of the last scan that ran to its end; null before one has.
    private int? _completed;
    // What is shown is an interim: the next result replaces it, whatever it holds.
    private bool _partial;
    private uint _updateId = (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>A library over the folders of the options.</summary>
    public FolderLibrary(FolderLibraryOptions options, ILogger<FolderLibrary>? logger = null)
    {
        Options = options;
        _logger = logger ?? NullLogger<FolderLibrary>.Instance;
        Previews = new(options.PreviewFolder, [.. options.Folders], options.SavePreviews, _logger);
        _cache = options.CacheFile is { Length: > 0 } file ? new(file, _logger, options.Probe?.Identity) : null;
        _scanner = new([.. options.Folders], _logger, _cache, options.CacheInterval, options.Probe);
        // Root and the three views exist before the first scan.
        _current = new FolderScanner([], _logger).Scan(new(), CancellationToken.None);
    }

    internal FolderLibraryOptions Options { get; }

    internal PreviewStore Previews { get; }

    // Everything listed now; a file may be listed more than once.
    internal IEnumerable<DidlObject> Listed => _current.Objects.Values;

    // The files that could not be read, to notice when they are others.
    internal string Unread => string.Join('\n', _current.Files.Where(f => f.Value.Metadata.Failed)
        .Select(f => f.Key).Order(StringComparer.Ordinal));

    internal int Scans => Volatile.Read(ref _scans);

    // How many watchers were started.
    internal int Watched => Volatile.Read(ref _watched);

    internal void CountWatcher() => Interlocked.Increment(ref _watched);

    /// <inheritdoc/>
    public IReadOnlyList<string> MimeTypes => MediaFormats.MimeTypes;

    /// <inheritdoc/>
    public uint SystemUpdateId => Volatile.Read(ref _updateId);

    /// <inheritdoc/>
    public event EventHandler? Changed;

    /// <inheritdoc/>
    public async Task RunAsync(CancellationToken ct)
    {
        using var watcher = new FolderWatcher(this, _logger);
        await watcher.RunAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Reads the folders again. Browsing continues on the old content meanwhile.</summary>
    public async Task ScanAsync(CancellationToken ct)
    {
        await _scan.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Snapshot previous;
            lock (_publish)
            {
                previous = _current;
                _touched.Clear();
                _scanning = true;
            }
            // While there is nothing to show, what has been read is better than nothing.
            var first = _completed is null or 0;
            var next = await Task.Run(() =>
            {
                _cache?.Load();
                try
                {
                    return _scanner.Scan(previous, ct, first ? Show : null, Options.InterimInterval);
                }
                catch
                {
                    // What has been read need not be read again.
                    _cache?.Flush();
                    throw;
                }
            }, ct).ConfigureAwait(false);
            _completed = next.Media.Count;
            Interlocked.Increment(ref _scans);
            bool changed;
            // Published first: writing the cache need not be waited for.
            lock (_publish)
            {
                next = Touched(next);
                changed = _partial || next.Fingerprint != _current.Fingerprint;
                _partial = false;
                if (changed)
                {
                    _current = next;
                    Interlocked.Increment(ref _updateId);
                    _logger.LogInformation("{Count} media files", next.Files.Count);
                }
            }
            await Task.Run(() => Previews.Clean(next), CancellationToken.None).ConfigureAwait(false);
            // Not cancellable: what is published must be announced.
            if (_cache is not null)
                await Task.Run(() => _cache.Update(next, [.. Options.Folders]), CancellationToken.None)
                    .ConfigureAwait(false);
            if (!changed) return;
        }
        finally
        {
            _scanning = false;
            _scan.Release();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    ScanProgress IScanProgress.Progress
    {
        get
        {
            if (!_scanning) return new(false, false, _completed ?? 0, _completed, SystemUpdateId);
            var looking = _scanner.Looking;
            return looking
                ? new(true, true, _scanner.Found, null, SystemUpdateId)
                : new(true, false, _scanner.Read, _scanner.Found, SystemUpdateId);
        }
    }

    private void Show(Snapshot partial)
    {
        lock (_publish)
        {
            _current = Touched(partial);
            _partial = true;
            Interlocked.Increment(ref _updateId);
        }
        _logger.LogInformation("{Count} media files listed, {Read} read", partial.Media.Count, _scanner.Read);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // A folder was changed through the server.
    internal void Refresh(string folder)
    {
        lock (_publish)
        {
            if (_scanning) _touched.Add(folder);
            _current = Patch(_current, folder);
            Interlocked.Increment(ref _updateId);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private Snapshot Touched(Snapshot snapshot) => _touched.Aggregate(snapshot, Patch);

    private Snapshot Patch(Snapshot snapshot, string folder)
    {
        try
        {
            return new FolderScanner([.. Options.Folders], _logger, probe: Options.Probe)
                .Patch(snapshot, folder, CancellationToken.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(e, "Folder {Folder} cannot be read", folder);
            return snapshot;
        }
    }

    string? IFileLibrary.FolderPath(string containerId) => _current.Folders.GetValueOrDefault(containerId);

    // Only what lies in a folder is a file to delete: not the entry of a playlist, an artist or an album.
    string? IFileLibrary.FilePath(string objectId)
    {
        var snapshot = _current;
        if (snapshot.Objects.GetValueOrDefault(objectId) is not { } found
            || !snapshot.Folders.ContainsKey(found.ParentId)) return null;
        if (snapshot.Playlists.TryGetValue(objectId, out var list)) return list;
        return found is DidlItem { Resources: [var resource, ..] }
            && resource.Uri.OriginalString is ['m', 'e', 'd', 'i', 'a', '/', .. var key]
            ? snapshot.Media.GetValueOrDefault(key)?.Path : null;
    }

    /// <inheritdoc/>
    public ValueTask<DidlObject?> GetAsync(string objectId, CancellationToken ct) =>
        ValueTask.FromResult(_current.Objects.GetValueOrDefault(objectId));

    /// <inheritdoc/>
    public ValueTask<BrowseResult> GetChildrenAsync(string containerId, int start, int count,
        IReadOnlyList<SortField> sort, CancellationToken ct)
    {
        var snapshot = _current;
        // A running scan reads the folder someone looks at first.
        if (snapshot.Folders.TryGetValue(containerId, out var folder)) _scanner.Focus = folder;
        return ValueTask.FromResult(Page(snapshot.Children.GetValueOrDefault(containerId) ?? [], start, count, sort));
    }

    /// <inheritdoc/>
    public ValueTask<BrowseResult> SearchAsync(string containerId, SearchCriteria criteria, int start, int count,
        IReadOnlyList<SortField> sort, CancellationToken ct)
    {
        var snapshot = _current;
        var found = new List<DidlObject>();
        // A file listed under several views is reported once; the folders come first.
        var seen = new HashSet<Uri>();
        var pending = new Stack<string>([containerId]);
        while (pending.TryPop(out var id))
        {
            ct.ThrowIfCancellationRequested();
            var children = snapshot.Children.GetValueOrDefault(id) ?? [];
            foreach (var child in children)
            {
                if (child is DidlItem item && !seen.Add(item.Resources[0].Uri)) continue;
                if (criteria.Matches(child)) found.Add(child);
            }
            for (var i = children.Count - 1; i >= 0; i--)
                if (children[i] is DidlContainer) pending.Push(children[i].Id);
        }
        return ValueTask.FromResult(Page(found, start, count, sort));
    }

    /// <inheritdoc/>
    public ValueTask<MediaResource?> OpenMediaAsync(string resourceId, CancellationToken ct) =>
        ValueTask.FromResult(_current.Media.TryGetValue(resourceId, out var file) ? Open(file, file.MimeType) : null);

    /// <inheritdoc/>
    public ValueTask<MediaResource?> OpenArtAsync(string resourceId, CancellationToken ct)
    {
        if (!_current.Art.TryGetValue(resourceId, out var file)) return ValueTask.FromResult<MediaResource?>(null);
        if (!file.Embedded) return ValueTask.FromResult(Open(file, file.MimeType));

        // Embedded pictures are read when asked for, not kept in memory.
        var picture = IsInside(file) ? MediaMetadata.Picture(file.Path, file.MimeType) : null;
        return ValueTask.FromResult(picture is { } found
            ? new MediaResource(new MemoryStream(found.Data, writable: false), found.MimeType)
            : null);
    }

    // The file or a folder above it may have been replaced by a link since the scan.
    private static bool IsInside(SharedFile file)
    {
        try
        {
            for (FileSystemInfo? entry = new FileInfo(file.Path); entry is not null;
                entry = entry is FileInfo f ? f.Directory : ((DirectoryInfo)entry).Parent)
            {
                if (entry.FullName.TrimEnd(Path.DirectorySeparatorChar)
                    == file.Root.TrimEnd(Path.DirectorySeparatorChar)) return true;
                if (!entry.Exists || entry.LinkTarget is not null) return false;
            }
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private MediaResource? Open(SharedFile file, string mimeType)
    {
        if (!IsInside(file)) return null;
        try
        {
            // The user's own edits and deletions must not wait for a player.
            var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 128 * 1024, useAsync: true);
            return new(stream, mimeType, File.GetLastWriteTimeUtc(file.Path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(e, "{Path} cannot be opened", file.Path);
            return null;
        }
    }

    private static BrowseResult Page(IReadOnlyList<DidlObject> all, int start, int count,
        IReadOnlyList<SortField> sort)
    {
        IEnumerable<DidlObject> ordered = all;
        if (sort.Count > 0)
        {
            var sorted = all.OrderBy(_ => 0);
            foreach (var field in sort)
            {
                Func<DidlObject, string> key = field.Property switch
                {
                    "dc:title" => o => o.Title,
                    "dc:date" => o => o.Date ?? "",
                    "upnp:class" => o => o.UpnpClass,
                    "upnp:artist" => o => o.Artist ?? "",
                    "upnp:album" => o => o.Album ?? "",
                    _ => o => (o.OriginalTrackNumber ?? 0).ToString("D10", System.Globalization.CultureInfo.InvariantCulture),
                };
                sorted = field.Descending
                    ? sorted.ThenByDescending(key, StringComparer.OrdinalIgnoreCase)
                    : sorted.ThenBy(key, StringComparer.OrdinalIgnoreCase);
            }
            ordered = sorted;
        }
        return new([.. ordered.Skip(start).Take(count)], all.Count);
    }
}
