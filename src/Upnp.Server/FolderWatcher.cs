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

    // For a folder that exists but cannot be watched.
    private static readonly TimeSpan Unwatched = TimeSpan.FromMinutes(5);

    private readonly Channel<bool> _changes =
        Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.Ordinal);
    // Folders whose watcher gave up, and when.
    private readonly ConcurrentDictionary<string, long> _failed = new(StringComparer.Ordinal);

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
        if (Roots.Any(r => !_watchers.ContainsKey(r) && !missing.Contains(r)) && due > Unwatched) due = Unwatched;

        var since = Stopwatch.StartNew();
        while (true)
        {
            var wait = due == TimeSpan.MaxValue ? Timeout.InfiniteTimeSpan : due - since.Elapsed;
            if (wait != Timeout.InfiniteTimeSpan && wait <= TimeSpan.Zero) return;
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
                if (missing.Exists(Directory.Exists)) return;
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
        foreach (var root in Roots)
        {
            var exists = Directory.Exists(root);
            var failed = _failed.TryGetValue(root, out var at);
            if (!exists || failed)
            {
                if (_watchers.Remove(root, out var gone)) gone.Dispose();
                // A new watcher that fails at once would cause one scan after the other.
                if (exists && Stopwatch.GetElapsedTime(at) < Unwatched) continue;
                _failed.TryRemove(root, out _);
                if (!exists) continue;
            }
            if (_watchers.ContainsKey(root)) continue;
            FileSystemWatcher? watcher = null;
            try
            {
                watcher = new(root) { IncludeSubdirectories = true };
                watcher.Created += OnChange;
                watcher.Changed += OnChange;
                watcher.Deleted += OnChange;
                watcher.Renamed += OnChange;
                // Events were lost; the next full scan finds them.
                watcher.Error += (_, e) =>
                {
                    logger.LogWarning(e.GetException(), "Watching {Folder} lost events", root);
                    // After an overflow the watcher goes on. Anything else may have left it dead or partly deaf.
                    if (e.GetException() is not InternalBufferOverflowException)
                        _failed[root] = Stopwatch.GetTimestamp();
                    _changes.Writer.TryWrite(true);
                };
                watcher.EnableRaisingEvents = true;
                _watchers.Add(root, watcher);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // For example the inotify limit of Linux; the periodic rescan still works.
                logger.LogWarning(e, "{Folder} cannot be watched", root);
                watcher?.Dispose();
            }
        }
    }

    private void OnChange(object sender, FileSystemEventArgs e) => _changes.Writer.TryWrite(true);
}
