using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Upnp.Core;

namespace Upnp.Server;

/// <summary>Scans on noticed changes and, because watching can miss some, every so often.</summary>
internal sealed class FolderWatcher(FolderLibrary library, ILogger logger) : IDisposable
{
    // Continuous writing must not put a scan off for ever.
    private const int MaxDebounceRounds = 15;

    private readonly Channel<bool> _changes =
        Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.Ordinal);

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

    private async Task NextAsync(CancellationToken ct)
    {
        using var interval = CancellationTokenSource.CreateLinkedTokenSource(ct);
        interval.CancelAfter(library.Options.RescanInterval);
        try
        {
            await _changes.Reader.ReadAsync(interval.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return;
        }

        for (var round = 0; round < MaxDebounceRounds; round++)
        {
            await Task.Delay(library.Options.Debounce, ct).ConfigureAwait(false);
            if (!_changes.Reader.TryRead(out _)) break;
        }
    }

    private void Watch()
    {
        foreach (var root in library.Options.Folders.Select(Path.GetFullPath).Distinct())
        {
            if (!Directory.Exists(root))
            {
                if (_watchers.Remove(root, out var gone)) gone.Dispose();
                continue;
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
