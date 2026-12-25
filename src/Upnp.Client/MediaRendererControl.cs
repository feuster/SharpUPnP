using System.Threading.Channels;
using Upnp.Core;

namespace Upnp.Client;

/// <summary>AVTransport's states.</summary>
public enum TransportState
{
    /// <summary>No URI set.</summary>
    NoMediaPresent,
    /// <summary>Ready or finished.</summary>
    Stopped,
    /// <summary>Loading.</summary>
    Transitioning,
    /// <summary>Playing.</summary>
    Playing,
    /// <summary>Paused.</summary>
    PausedPlayback,
}

/// <summary>Everything a renderer is doing, except the position.</summary>
/// <param name="Transport">The transport state.</param>
/// <param name="Uri">The media set, null when none.</param>
/// <param name="Metadata">Its description, when a readable one came with it.</param>
/// <param name="MetadataXml">The description as it was received.</param>
/// <param name="Duration">Length of the media, null when unknown.</param>
/// <param name="Volume">0 to 100.</param>
/// <param name="Mute">Whether sound is off.</param>
/// <param name="Failed">The last command did not work.</param>
public sealed record RendererState(TransportState Transport, Uri? Uri, DidlItem? Metadata, string? MetadataXml,
    TimeSpan? Duration, int Volume, bool Mute, bool Failed)
{
    /// <summary>How the queue is repeated.</summary>
    public RepeatMode Repeat { get; init; }
    /// <summary>The number of the media in the queue, from 1; 0 without media.</summary>
    public int Track { get; init; }
    /// <summary>How many the queue holds; 1 for media that is no queue, 0 without media.</summary>
    public int Tracks { get; init; }
    /// <summary>Whether there is one to go on to.</summary>
    public bool HasNext => Tracks > 1 && (Repeat == RepeatMode.All || Track < Tracks);
    /// <summary>Whether there is one to go back to.</summary>
    public bool HasPrevious => Tracks > 1 && (Repeat == RepeatMode.All || Track > 1);
    /// <summary>Whether the media is part of a queue; repeating applies only then.</summary>
    public bool Queued { get; init; }
}

/// <summary>How a queue is repeated.</summary>
public enum RepeatMode
{
    /// <summary>It is played once.</summary>
    Off,
    /// <summary>The same track again and again.</summary>
    One,
    /// <summary>After the last comes the first.</summary>
    All,
}

/// <summary>One track of a queue.</summary>
/// <param name="Uri">Where it is, http or https.</param>
/// <param name="Item">Its description.</param>
public sealed record QueueEntry(Uri Uri, DidlItem? Item);

/// <summary>The only way to change what a renderer does, for controllers and a local user interface alike.</summary>
/// <remarks>Refused commands throw <see cref="UpnpException"/>.</remarks>
public interface IMediaRendererControl
{
    /// <summary>What the renderer is doing.</summary>
    RendererState State { get; }
    /// <summary>Time played.</summary>
    TimeSpan Position { get; }
    /// <summary>Raised after every change, on the thread that made it.</summary>
    event EventHandler<RendererState>? StateChanged;
    /// <summary>Sets the media; an empty URI removes it. A playing renderer goes on with the new one.</summary>
    Task SetUriAsync(Uri? uri, string? didlMetadata, CancellationToken ct);
    /// <summary>Plays the entry at <paramref name="index"/> and, after it, those that follow. Setting a URI ends the
    /// queue.</summary>
    Task PlayQueueAsync(IReadOnlyList<QueueEntry> queue, int index, CancellationToken ct);
    /// <summary>Goes <paramref name="tracks"/> on in the queue, backwards when negative.</summary>
    Task SkipAsync(int tracks, CancellationToken ct);
    /// <summary>Repeats the queue, one track of it, or nothing.</summary>
    Task SetRepeatAsync(RepeatMode mode, CancellationToken ct);
    /// <summary>Starts or resumes.</summary>
    Task PlayAsync(CancellationToken ct);
    /// <summary>Pauses.</summary>
    Task PauseAsync(CancellationToken ct);
    /// <summary>Stops.</summary>
    Task StopAsync(CancellationToken ct);
    /// <summary>Jumps within the media.</summary>
    Task SeekAsync(TimeSpan position, CancellationToken ct);
    /// <summary>Sets the volume, kept within 0 to 100.</summary>
    Task SetVolumeAsync(int percent, CancellationToken ct);
    /// <summary>Turns sound off or on.</summary>
    Task SetMuteAsync(bool mute, CancellationToken ct);
}

/// <summary>Runs the commands one after another over a playback backend.</summary>
public sealed class MediaRendererControl : IMediaRendererControl, IAsyncDisposable
{
    private static readonly TimeSpan Unwind = TimeSpan.FromSeconds(2);
    // Each waiting command holds memory, and any controller can send them.
    private const int MaxWaiting = 64;
    private readonly IMediaPlaybackBackend _backend;
    private readonly TimeSpan _timeout;
    private readonly Channel<Func<Task>> _commands = Channel.CreateUnbounded<Func<Task>>();
    private readonly CancellationTokenSource _stopped = new();
    private readonly Task _worker;
    private readonly Lock _lock = new();
    private CancellationTokenSource _load = new();
    // Cancelled a while after a stop or a new URI: a call that hangs must not hold them up.
    private CancellationTokenSource _hurry = new();
    private CancellationToken _hurried;
    private int _waiting;
    private volatile RendererState _state;
    private volatile int _generation;
    private TimeSpan? _startAt;
    // Null when the media was set on its own, by a controller.
    private IReadOnlyList<QueueEntry>? _queue;
    private int _index;
    // Of the start that ran last: its cancellation, and whether it was to end paused.
    private CancellationToken _loading;
    private bool _startsPaused;

    /// <summary>Controls a backend; a call to it that takes longer than the timeout has failed.</summary>
    public MediaRendererControl(IMediaPlaybackBackend backend, TimeSpan? commandTimeout = null)
    {
        _backend = backend;
        _timeout = commandTimeout ?? TimeSpan.FromSeconds(30);
        _state = new(TransportState.NoMediaPresent, null, null, null, null, Math.Clamp(backend.Volume, 0, 100),
            backend.Mute, false);
        _backend.StateChanged += OnBackend;
        _backend.VolumeChanged += OnVolume;
        _backend.MetadataChanged += OnMetadata;
        _backend.PositionChanged += OnPosition;
        _worker = Task.Run(WorkAsync);
    }

    /// <inheritdoc/>
    public RendererState State => _state;

    /// <inheritdoc/>
    public TimeSpan Position =>
        _state.Transport is TransportState.Playing or TransportState.PausedPlayback ? _backend.Position : default;

    /// <inheritdoc/>
    public event EventHandler<RendererState>? StateChanged;

    /// <inheritdoc/>
    public Task SetUriAsync(Uri? uri, string? didlMetadata, CancellationToken ct)
    {
        if (uri is { OriginalString.Length: 0 }) uri = null;
        // A controller could otherwise make this device open local files or shares.
        if (uri is not null && !(uri.IsAbsoluteUri && uri.Scheme is "http" or "https"))
            return Task.FromException(new UpnpException(new(716), "Only http and https can be played"));
        var item = Read(didlMetadata);

        return RunAsync(load =>
        {
            _queue = null;
            return ReplaceAsync(uri, item, didlMetadata, load, play: false);
        }, ct, overtakes: true);
    }

    /// <inheritdoc/>
    public Task PlayQueueAsync(IReadOnlyList<QueueEntry> queue, int index, CancellationToken ct)
    {
        if (index < 0 || index >= queue.Count) return Task.FromException(new UpnpException(new(711), "No such track"));
        if (queue.Any(e => !(e.Uri.IsAbsoluteUri && e.Uri.Scheme is "http" or "https")))
            return Task.FromException(new UpnpException(new(716), "Only http and https can be played"));
        return RunAsync(load =>
        {
            _queue = queue;
            return EntryAsync(index, load, play: true);
        }, ct, overtakes: true);
    }

    /// <inheritdoc/>
    public Task SkipAsync(int tracks, CancellationToken ct)
    {
        var state = _state;
        // Refused here: a command that overtakes ends the load that runs, also when it then does nothing.
        if (tracks == 0 || !(tracks > 0 ? state.HasNext : state.HasPrevious)) return Task.FromException(NotNow());
        return RunAsync(load =>
        {
            if (_queue is not { } queue) return Task.CompletedTask;
            var index = _index + tracks;
            if (_state.Repeat == RepeatMode.All) index = ((index % queue.Count) + queue.Count) % queue.Count;
            // A second press may come before the first has arrived: at the end it stays on the last.
            index = Math.Clamp(index, 0, queue.Count - 1);
            var paused = _state.Transport == TransportState.PausedPlayback
                || (_state.Transport == TransportState.Transitioning && _startsPaused);
            return EntryAsync(index, load, play: !paused, start: true);
        }, ct, overtakes: true);
    }

    /// <inheritdoc/>
    public Task SetRepeatAsync(RepeatMode mode, CancellationToken ct) => RunAsync(_ =>
    {
        Set(_state with { Repeat = mode });
        return Task.CompletedTask;
    }, ct);

    private Task EntryAsync(int index, CancellationToken load, bool play, bool start = true)
    {
        _index = index;
        var entry = _queue![index];
        var xml = entry.Item is null ? null : DidlLiteSerializer.Write([entry.Item]);
        return ReplaceAsync(entry.Uri, entry.Item, xml, load, play, start);
    }

    // With start the media runs afterwards, else only what ran before goes on.
    private async Task ReplaceAsync(Uri? uri, DidlItem? item, string? didlMetadata, CancellationToken load, bool play,
        bool start = false)
    {
            var before = _state.Transport;
            var resume = uri is not null && before is TransportState.Playing or TransportState.Transitioning
                or TransportState.PausedPlayback;
            var paused = before == TransportState.PausedPlayback
                || (before == TransportState.Transitioning && _startsPaused);
            // A queue starts by itself; a track of it that is picked while paused stays paused.
            if (start || play) (resume, paused) = (uri is not null, !play);
            if (before is not (TransportState.NoMediaPresent or TransportState.Stopped))
                await CallAsync(_backend.StopAsync, default, fatal: true).ConfigureAwait(false);
            _generation++;
            _startAt = null;
            Set(_state with
            {
                Transport = uri is null ? TransportState.NoMediaPresent
                    : resume ? TransportState.Transitioning : TransportState.Stopped,
                Uri = uri,
                Metadata = item,
                MetadataXml = item is null ? null : didlMetadata,
                // Zero means unknown.
                Duration = item?.Resources.FirstOrDefault(r => r.Duration > TimeSpan.Zero)?.Duration,
                Failed = false,
                Track = uri is null ? 0 : _queue is null ? 1 : _index + 1,
                Tracks = uri is null ? 0 : _queue?.Count ?? 1,
                Queued = uri is not null && _queue is not null,
            });
            if (resume) await StartAsync(load, play: !paused).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task PlayAsync(CancellationToken ct) => RunAsync(async load =>
    {
        switch (_state.Transport)
        {
            case TransportState.NoMediaPresent:
                throw NotNow();
            case TransportState.Stopped:
                await StartAsync(load, play: true).ConfigureAwait(false);
                break;
            case TransportState.PausedPlayback:
                await CallAsync(_backend.PlayAsync, _hurried, fatal: true).ConfigureAwait(false);
                Set(_state with { Transport = TransportState.Playing, Failed = false });
                break;
        }
    }, ct);

    /// <inheritdoc/>
    public Task PauseAsync(CancellationToken ct) => RunAsync(async _ =>
    {
        if (_state.Transport == TransportState.PausedPlayback) return;
        if (_state.Transport != TransportState.Playing) throw NotNow();
        await CallAsync(_backend.PauseAsync, _hurried, fatal: false).ConfigureAwait(false);
        Set(_state with { Transport = TransportState.PausedPlayback, Failed = false });
    }, ct);

    /// <inheritdoc/>
    public Task StopAsync(CancellationToken ct) => RunAsync(async _ =>
    {
        if (_state.Transport == TransportState.NoMediaPresent) throw NotNow();
        _startAt = null;
        if (_state.Transport == TransportState.Stopped) return;
        _generation++;
        await CallAsync(_backend.StopAsync, default, fatal: true).ConfigureAwait(false);
        Set(_state with { Transport = TransportState.Stopped, Failed = false });
    }, ct, overtakes: true);

    /// <inheritdoc/>
    public Task SeekAsync(TimeSpan position, CancellationToken ct) => RunAsync(async _ =>
    {
        if (_state.Transport is TransportState.NoMediaPresent or TransportState.Transitioning) throw NotNow();
        if (position < TimeSpan.Zero || position > _state.Duration)
            throw new UpnpException(new(711), "Illegal seek target");
        if (_state.Transport == TransportState.Stopped) _startAt = position;
        else
        {
            await CallAsync(t => _backend.SeekAsync(position, t), _hurried, fatal: false).ConfigureAwait(false);
            Set(_state with { Failed = false });
        }
    }, ct);

    /// <inheritdoc/>
    public Task SetVolumeAsync(int percent, CancellationToken ct) => RunAsync(async _ =>
    {
        var volume = Math.Clamp(percent, 0, 100);
        await CallAsync(t => _backend.SetVolumeAsync(volume, t), _hurried, fatal: false).ConfigureAwait(false);
        Set(_state with { Volume = volume, Failed = _state.Failed && !Running });
    }, ct);

    /// <inheritdoc/>
    public Task SetMuteAsync(bool mute, CancellationToken ct) => RunAsync(async _ =>
    {
        await CallAsync(t => _backend.SetMuteAsync(mute, t), _hurried, fatal: false).ConfigureAwait(false);
        Set(_state with { Mute = mute, Failed = _state.Failed && !Running });
    }, ct);

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        _backend.StateChanged -= OnBackend;
        _backend.VolumeChanged -= OnVolume;
        _backend.MetadataChanged -= OnMetadata;
        _backend.PositionChanged -= OnPosition;
        CancelLoad();
        _commands.Writer.TryComplete();
        await _stopped.CancelAsync().ConfigureAwait(false);
        await _worker.ConfigureAwait(false);
        await _backend.DisposeAsync().ConfigureAwait(false);
    }

    private static UpnpException NotNow() => new(UpnpErrorCode.TransitionNotAvailable, "Transition not available");

    private static DidlItem? Read(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return null;
        try
        {
            return DidlLiteSerializer.Read(xml).OfType<DidlItem>().FirstOrDefault();
        }
        catch (UpnpParseException)
        {
            // The URI can be played without a description.
            return null;
        }
    }

    // A failure while running leaves the playback alone, so the next command that works takes it back. Why a
    // stopped renderer failed stays.
    private bool Running => _state.Transport is TransportState.Playing or TransportState.PausedPlayback;

    // Stop and a new URI must not wait for media that is still loading.
    private void CancelLoad()
    {
        lock (_lock)
        {
            _load.Cancel();
            _load = new();
        }
    }

    // When cancelled, the state stays as it is: the command that cancelled is next and stops the backend.
    private async Task StartAsync(CancellationToken load, bool play)
    {
        _startsPaused = !play;
        if (load.IsCancellationRequested) return;
        _loading = load;
        var (uri, item) = (_state.Uri!, _state.Metadata);
        _generation++;
        Set(_state with { Transport = TransportState.Transitioning, Failed = false });
        try
        {
            await CallAsync(t => _backend.LoadAsync(uri, item, t), load, fatal: true).ConfigureAwait(false);
            if (_startAt is { } position && !(position > _backend.Duration))
                await CallAsync(t => _backend.SeekAsync(position, t), load, fatal: true).ConfigureAwait(false);
            if (play) await CallAsync(_backend.PlayAsync, load, fatal: true).ConfigureAwait(false);
        }
        catch (Exception) when (load.IsCancellationRequested)
        {
            return;
        }
        _startAt = null;
        Set(_state with
        {
            Transport = play ? TransportState.Playing : TransportState.PausedPlayback,
            Duration = _backend.Duration ?? _state.Duration,
        });
    }

    // A backend that fails or hangs takes the next command. A failed load, start or stop leaves it stopped.
    // Every failure shows in the state: a controller that was answered early learns it there only.
    private async Task CallAsync(Func<CancellationToken, Task> call, CancellationToken ct, bool fatal)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct, _stopped.Token);
        limit.CancelAfter(_timeout);
        try
        {
            limit.Token.ThrowIfCancellationRequested();
            // On the pool: a backend may block its caller.
            var running = Task.Run(() => call(limit.Token), CancellationToken.None);
            try
            {
                await running.WaitAsync(limit.Token).ConfigureAwait(false);
            }
            finally
            {
                // Give a cancelled call the time to end: the next one must not overlap it.
                if (!running.IsCompleted)
                    await Task.WhenAny(running, Task.Delay(Unwind)).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested && !_stopped.IsCancellationRequested)
        {
            UpnpDiagnostics.Report(e);
            if (fatal)
            {
                await SilenceAsync().ConfigureAwait(false);
                if (_state.Transport != TransportState.NoMediaPresent)
                    Set(_state with { Transport = TransportState.Stopped, Failed = true });
            }
            else if (Running) Set(_state with { Failed = true });
            throw new UpnpException(UpnpErrorCode.ActionFailed, "Playback failed");
        }
    }

    // Whatever went wrong, nothing shall go on playing behind a STOPPED state.
    private async Task SilenceAsync()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stopped.Token);
        limit.CancelAfter(_timeout);
        try
        {
            await Task.Run(() => _backend.StopAsync(limit.Token), CancellationToken.None).WaitAsync(limit.Token)
                .ConfigureAwait(false);
        }
        catch (Exception e)
        {
            UpnpDiagnostics.Report(e);
        }
    }

    private void Set(RendererState state)
    {
        if (state == _state) return;
        _state = state;
        // One at a time: a failing subscriber must not break the renderer or keep the others from hearing.
        foreach (var handler in Delegate.EnumerateInvocationList(StateChanged))
        {
            try
            {
                handler(this, state);
            }
            catch (Exception e)
            {
                UpnpDiagnostics.Report(e);
            }
        }
    }

    private void OnBackend(object? sender, PlaybackStateChangedEventArgs e)
    {
        if (e.State is not (PlaybackState.Ended or PlaybackState.Failed)) return;
        var generation = _generation;
        // Taken now: a stop or a new URI that comes from here on also ends the load of the next track.
        CancellationToken load;
        lock (_lock) load = _load.Token;
        _commands.Writer.TryWrite(async () =>
        {
            // News about media that has been replaced meanwhile is of no interest.
            if (generation != _generation || _loading.IsCancellationRequested
                || _state.Transport is TransportState.NoMediaPresent or TransportState.Stopped) return;
            if (e.State == PlaybackState.Ended && !load.IsCancellationRequested && Following() is { } next)
            {
                try
                {
                    await AdvanceAsync(next, load).ConfigureAwait(false);
                }
                // The state says that it failed; this worker has to go on.
                catch (Exception x)
                {
                    UpnpDiagnostics.Report(x);
                }
                return;
            }
            Set(_state with { Transport = TransportState.Stopped, Failed = e.State == PlaybackState.Failed });
        });
    }

    // The track that comes by itself. A station that ends has broken off: it does not lead to the next one.
    private int? Following()
    {
        if (_queue is not { } queue
            || queue[_index].Item?.UpnpClass.EndsWith("Broadcast", StringComparison.Ordinal) == true) return null;
        if (_state.Repeat == RepeatMode.One) return _index;
        if (_index + 1 < queue.Count) return _index + 1;
        return _state.Repeat == RepeatMode.All ? 0 : null;
    }

    // Without a STOPPED in between: a controller would take that for the end.
    private Task AdvanceAsync(int index, CancellationToken load)
    {
        _index = index;
        var entry = _queue![index];
        _startAt = null;
        _generation++;
        Set(_state with
        {
            Transport = TransportState.Transitioning,
            Uri = entry.Uri,
            Metadata = entry.Item,
            MetadataXml = entry.Item is null ? null : DidlLiteSerializer.Write([entry.Item]),
            Duration = entry.Item?.Resources.FirstOrDefault(r => r.Duration > TimeSpan.Zero)?.Duration,
            Failed = false,
            Track = index + 1,
        });
        return StartAsync(load, play: true);
    }

    // The values are read when the update runs, so that an older event cannot undo a newer change.
    private void OnVolume(object? sender, VolumeChangedEventArgs e) => Post(() =>
        Set(_state with { Volume = Math.Clamp(_backend.Volume, 0, 100), Mute = _backend.Mute }));

    private void OnPosition(object? sender, PositionChangedEventArgs e)
    {
        if (_backend.Duration is { } duration && duration > TimeSpan.Zero && duration != _state.Duration)
            Learn(null);
    }

    private void OnMetadata(object? sender, MetadataChangedEventArgs e) => Learn(e.Metadata);

    // What the backend finds out about the media that is loading or playing. A controller's description stays.
    private void Learn(DidlItem? item)
    {
        var generation = _generation;
        Post(() =>
        {
            if (generation != _generation || _state.Uri is null) return;
            Set(_state with
            {
                Metadata = _state.Metadata ?? item,
                Duration = _backend.Duration is { } duration && duration > TimeSpan.Zero ? duration : _state.Duration,
            });
        });
    }

    private void Post(Action update) => _commands.Writer.TryWrite(() =>
    {
        update();
        return Task.CompletedTask;
    });

    // A command that overtakes cancels loads ahead of it and then runs in any case: the caller's token only
    // ends the waiting.
    private Task RunAsync(Func<CancellationToken, Task> command, CancellationToken ct, bool overtakes = false)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = Task.CompletedTask;
        lock (_lock)
        {
            // Stop and a new URI are always taken.
            if (!overtakes && _waiting >= MaxWaiting)
                return Task.FromException(new UpnpException(UpnpErrorCode.ActionFailed, "Too many commands"));
            if (overtakes)
            {
                _hurry.CancelAfter(Unwind);
                _hurry = new();
                // Not Cancel: the backend's callbacks would run here, under the lock and on the caller's thread.
                cancelled = _load.CancelAsync();
                _load = new();
            }
            var load = _load.Token;
            var hurry = _hurry.Token;
            _waiting++;
            var queued = _commands.Writer.TryWrite(async () =>
            {
                try
                {
                    if (!overtakes) ct.ThrowIfCancellationRequested();
                    await Task.WhenAny(cancelled, Task.Delay(_timeout, _stopped.Token)).ConfigureAwait(false);
                    _ = cancelled.Exception;
                    _hurried = hurry;
                    await command(load).ConfigureAwait(false);
                    done.TrySetResult();
                }
                catch (OperationCanceledException)
                {
                    done.TrySetCanceled();
                }
                catch (Exception e)
                {
                    done.TrySetException(e);
                }
                finally
                {
                    lock (_lock) _waiting--;
                }
            });
            ObjectDisposedException.ThrowIf(!queued, this);
        }
        return done.Task.WaitAsync(ct);
    }

    private async Task WorkAsync()
    {
        await foreach (var command in _commands.Reader.ReadAllAsync().ConfigureAwait(false))
            await command().ConfigureAwait(false);
    }
}
