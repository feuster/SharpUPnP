using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Upnp.Core;

namespace Upnp.Server;

/// <summary>Scans on noticed changes and, because watching can miss some, every so often.</summary>
internal sealed class FolderWatcher(FolderLibrary library, ILogger logger) : IDisposable
{
    // Continuous writing must not put a scan off for ever.
    private const int MaxDebounceRounds = 15;

    // For a folder that exists but cannot be watched completely.
    private static readonly TimeSpan Unwatched = TimeSpan.FromMinutes(5);

    // Timers refuse to wait longer than 49 days, so long waits are taken in steps.
    private static readonly TimeSpan MaxWait = TimeSpan.FromDays(1);

    private string _unread = "";
    private TimeSpan _retry;

    private readonly Channel<bool> _changes =
        Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.Ordinal);
    // Folders of which parts are not watched.
    private readonly ConcurrentDictionary<string, bool> _partial = new(StringComparer.Ordinal);
    // Of each watched folder, to notice one that was deleted and made anew: its watcher hears nothing.
    private readonly Dictionary<string, DateTime> _made = new(StringComparer.Ordinal);
    private bool _renew;
    private readonly ConcurrentDictionary<string, bool> _dead = new(StringComparer.Ordinal);

    /// <summary>False for errors that leave a watcher working: an unreadable subfolder, a burst of changes.</summary>
    internal static bool Deafens(Exception e) =>
        e is not (InternalBufferOverflowException or UnauthorizedAccessException);

    public async Task RunAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                // Watching starts before the scan, so nothing falls between them.
                Watch();
                try
                {
                    await library.ScanAsync(ct).ConfigureAwait(false);
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    logger.LogError(e, "Scanning the media folders failed");
                    UpnpDiagnostics.Report(e);
                }
                await NextAsync(ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    public void Dispose()
    {
        foreach (var watcher in _watchers.Values) watcher.Dispose();
        _watchers.Clear();
    }

    private IEnumerable<string> Roots => library.Options.Folders.Select(Path.GetFullPath).Distinct();

    // Returns on a change, when a missing folder appears, or when the next rescan is due.
    private async Task NextAsync(CancellationToken ct)
    {
        var missing = Roots.Where(r => !Directory.Exists(r)).ToList();
        var due = library.Options.RescanInterval is var every && every > TimeSpan.Zero ? every : TimeSpan.MaxValue;
        if (Roots.Any(r => !missing.Contains(r) && (!_watchers.ContainsKey(r) || _partial.ContainsKey(r)))
            && due > Unwatched) due = Unwatched;

        var unread = library.Unread;
        if (unread != _unread) _retry = library.Options.FailedRetryInterval;
        _unread = unread;
        if (unread.Length > 0 && due > _retry) due = _retry;

        var since = Stopwatch.StartNew();
        while (true)
        {
            var wait = due == TimeSpan.MaxValue ? Timeout.InfiniteTimeSpan : due - since.Elapsed;
            if (wait != Timeout.InfiniteTimeSpan && wait <= TimeSpan.Zero)
            {
                _renew = true;
                _retry = _retry < MaxWait ? _retry * 2 : MaxWait;
                return;
            }
            if (wait > MaxWait) wait = MaxWait;
            if (missing.Count > 0 && (wait == Timeout.InfiniteTimeSpan || wait > library.Options.RetryInterval))
                wait = library.Options.RetryInterval;
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timer.CancelAfter(wait);
            try
            {
                await _changes.Reader.ReadAsync(timer.Token).ConfigureAwait(false);
                break;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                if (missing.Exists(Directory.Exists))
                {
                    _renew = true;
                    return;
                }
            }
        }

        for (var round = 0; round < MaxDebounceRounds; round++)
        {
            await Task.Delay(library.Options.Debounce, ct).ConfigureAwait(false);
            if (!_changes.Reader.TryRead(out _)) break;
        }
    }

    private void Watch()
    {
        // A watcher may be dead without having said so, so a timed rescan starts over.
        if (_renew)
        {
            Dispose();
            _partial.Clear();
            _renew = false;
        }
        foreach (var root in Roots)
        {
            if (!Directory.Exists(root))
            {
                if (_watchers.Remove(root, out var gone)) gone.Dispose();
                continue;
            }
            var made = Directory.GetCreationTimeUtc(root);
            if (_watchers.TryGetValue(root, out var old))
            {
                // On Windows a quickly recreated folder may keep the old time; there the watcher reports an error.
                if (_made.GetValueOrDefault(root) == made && !_dead.ContainsKey(root)) continue;
                _watchers.Remove(root);
                old.Dispose();
                _dead.TryRemove(root, out _);
            }
            _made[root] = made;
            FileSystemWatcher? watcher = null;
            try
            {
                watcher = new(root) { IncludeSubdirectories = true };
                watcher.Created += OnChange;
                watcher.Changed += OnChange;
                watcher.Deleted += OnChange;
                watcher.Renamed += OnChange;
                // Reaching the inotify watch limit is reported here too, once for every folder left out.
                bool enabled = false, told = false;
                watcher.Error += (_, e) =>
                {
                    var error = e.GetException();
                    if (!told) logger.LogWarning(error, "Watching {Folder} has gaps", root);
                    told = true;
                    if (Deafens(error)) _partial[root] = true;
                    // The folder itself is gone or was replaced: Windows calls that access denied.
                    if (enabled && error is UnauthorizedAccessException && !StillWatching(watcher))
                    {
                        _dead[root] = true;
                        _changes.Writer.TryWrite(true);
                    }
                    // Lost events are found by a scan. Gaps found while starting get one anyway.
                    if (enabled && error is not UnauthorizedAccessException) _changes.Writer.TryWrite(true);
                };
                watcher.EnableRaisingEvents = true;
                enabled = true;
                library.CountWatcher();
                _watchers.Add(root, watcher);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // For example too many inotify instances on Linux; the periodic rescan still works.
                logger.LogWarning(e, "{Folder} cannot be watched", root);
                watcher?.Dispose();
            }
        }
    }

    private static bool StillWatching(FileSystemWatcher watcher)
    {
        try
        {
            return watcher.EnableRaisingEvents;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    private void OnChange(object sender, FileSystemEventArgs e) => _changes.Writer.TryWrite(true);
}
