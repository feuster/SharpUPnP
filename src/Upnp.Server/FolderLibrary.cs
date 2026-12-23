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

    /// <summary>How often everything is read again, whether or not a change was noticed.</summary>
    public TimeSpan RescanInterval { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>How long it must be quiet after a change before the folders are read.</summary>
    public TimeSpan Debounce { get; set; } = TimeSpan.FromSeconds(2);
}

/// <summary>Publishes folders of audio, video and images. Empty until the first scan ends.</summary>
public sealed class FolderLibrary : IRefreshingLibrary
{
    private readonly ILogger _logger;
    private readonly FolderScanner _scanner;
    private readonly SemaphoreSlim _scan = new(1, 1);
    private volatile Snapshot _current;
    private uint _updateId = (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>A library over the folders of the options.</summary>
    public FolderLibrary(FolderLibraryOptions options, ILogger<FolderLibrary>? logger = null)
    {
        Options = options;
        _logger = logger ?? NullLogger<FolderLibrary>.Instance;
        _scanner = new([.. options.Folders], _logger);
        // Root and the three views exist before the first scan.
        _current = new FolderScanner([], _logger).Scan(new(), CancellationToken.None);
    }

    internal FolderLibraryOptions Options { get; }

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
            var previous = _current;
            var next = await Task.Run(() => _scanner.Scan(previous, ct), ct).ConfigureAwait(false);
            if (next.Fingerprint == previous.Fingerprint) return;
            _current = next;
            Interlocked.Increment(ref _updateId);
            _logger.LogInformation("{Count} media files", next.Files.Count);
        }
        finally
        {
            _scan.Release();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc/>
    public ValueTask<DidlObject?> GetAsync(string objectId, CancellationToken ct) =>
        ValueTask.FromResult(_current.Objects.GetValueOrDefault(objectId));

    /// <inheritdoc/>
    public ValueTask<BrowseResult> GetChildrenAsync(string containerId, int start, int count,
        IReadOnlyList<SortField> sort, CancellationToken ct) =>
        ValueTask.FromResult(Page(_current.Children.GetValueOrDefault(containerId) ?? [], start, count, sort));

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
