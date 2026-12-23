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
/// <param name="Failed">The last attempt to play did not work.</param>
public sealed record RendererState(TransportState Transport, Uri? Uri, DidlItem? Metadata, string? MetadataXml,
    TimeSpan? Duration, int Volume, bool Mute, bool Failed);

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
    private readonly IMediaPlaybackBackend _backend;
    private readonly TimeSpan _timeout;
    private readonly Channel<Func<Task>> _commands = Channel.CreateBounded<Func<Task>>(64);
    private readonly CancellationTokenSource _stopped = new();
    private readonly Task _worker;
    private readonly Lock _lock = new();
    private CancellationTokenSource _load = new();
    private volatile RendererState _state = new(TransportState.NoMediaPresent, null, null, null, null, 100, false,
        false);
    private volatile int _generation;

    /// <summary>Controls a backend; a call to it that takes longer than the timeout has failed.</summary>
    public MediaRendererControl(IMediaPlaybackBackend backend, TimeSpan? commandTimeout = null)
    {
        _backend = backend;
        _timeout = commandTimeout ?? TimeSpan.FromSeconds(30);
        _backend.StateChanged += OnBackend;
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

        CancelLoad();
        return RunAsync(async () =>
        {
            var resume = _state.Transport is TransportState.Playing or TransportState.Transitioning;
            if (_state.Transport is not (TransportState.NoMediaPresent or TransportState.Stopped))
                await CallAsync(_backend.StopAsync, default).ConfigureAwait(false);
            _generation++;
            Set(_state with
            {
                Transport = uri is null ? TransportState.NoMediaPresent : TransportState.Stopped,
                Uri = uri,
                Metadata = item,
                MetadataXml = item is null ? null : didlMetadata,
                Duration = item?.Resources.FirstOrDefault(r => r.Duration is not null)?.Duration,
                Failed = false,
            });
            if (resume && uri is not null) await StartAsync().ConfigureAwait(false);
        }, ct);
    }

    /// <inheritdoc/>
    public Task PlayAsync(CancellationToken ct) => RunAsync(async () =>
    {
        switch (_state.Transport)
        {
            case TransportState.NoMediaPresent:
                throw NotNow();
            case TransportState.Stopped:
                await StartAsync().ConfigureAwait(false);
                break;
            case TransportState.PausedPlayback:
                await CallAsync(_backend.PlayAsync, default).ConfigureAwait(false);
                Set(_state with { Transport = TransportState.Playing });
                break;
        }
    }, ct);

    /// <inheritdoc/>
    public Task PauseAsync(CancellationToken ct) => RunAsync(async () =>
    {
        if (_state.Transport == TransportState.PausedPlayback) return;
        if (_state.Transport != TransportState.Playing) throw NotNow();
        await CallAsync(_backend.PauseAsync, default).ConfigureAwait(false);
        Set(_state with { Transport = TransportState.PausedPlayback });
    }, ct);

    /// <inheritdoc/>
    public Task StopAsync(CancellationToken ct)
    {
        if (_state.Transport != TransportState.NoMediaPresent) CancelLoad();
        return RunAsync(async () =>
        {
            if (_state.Transport == TransportState.NoMediaPresent) throw NotNow();
            if (_state.Transport == TransportState.Stopped) return;
            _generation++;
            await CallAsync(_backend.StopAsync, default).ConfigureAwait(false);
            Set(_state with { Transport = TransportState.Stopped });
        }, ct);
    }

    /// <inheritdoc/>
    public Task SeekAsync(TimeSpan position, CancellationToken ct) => RunAsync(async () =>
    {
        if (_state.Transport is not (TransportState.Playing or TransportState.PausedPlayback)) throw NotNow();
        if (position < TimeSpan.Zero || position > _state.Duration)
            throw new UpnpException(new(711), "Illegal seek target");
        await CallAsync(token => _backend.SeekAsync(position, token), default).ConfigureAwait(false);
    }, ct);

    /// <inheritdoc/>
    public Task SetVolumeAsync(int percent, CancellationToken ct) => RunAsync(async () =>
    {
        var volume = Math.Clamp(percent, 0, 100);
        await CallAsync(token => _backend.SetVolumeAsync(volume, token), default).ConfigureAwait(false);
        Set(_state with { Volume = volume });
    }, ct);

    /// <inheritdoc/>
    public Task SetMuteAsync(bool mute, CancellationToken ct) => RunAsync(async () =>
    {
        await CallAsync(token => _backend.SetMuteAsync(mute, token), default).ConfigureAwait(false);
        Set(_state with { Mute = mute });
    }, ct);

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        _backend.StateChanged -= OnBackend;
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

    // Stop and a new URI must not wait for media that is still loading.
    private void CancelLoad()
    {
        lock (_lock) _load.Cancel();
    }

    private async Task StartAsync()
    {
        CancellationToken load;
        lock (_lock)
        {
            if (_load.IsCancellationRequested) _load = new();
            load = _load.Token;
        }
        var (uri, item) = (_state.Uri!, _state.Metadata);
        _generation++;
        Set(_state with { Transport = TransportState.Transitioning, Failed = false });
        try
        {
            await CallAsync(token => _backend.LoadAsync(uri, item, token), load).ConfigureAwait(false);
            await CallAsync(_backend.PlayAsync, load).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested)
        {
            // The command that cancelled says what happens next.
            Set(_state with { Transport = TransportState.Stopped });
            return;
        }
        Set(_state with { Transport = TransportState.Playing, Duration = _backend.Duration ?? _state.Duration });
    }

    // A backend that fails or hangs leaves a stopped renderer that takes the next command.
    private async Task CallAsync(Func<CancellationToken, Task> call, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct, _stopped.Token);
        limit.CancelAfter(_timeout);
        try
        {
            limit.Token.ThrowIfCancellationRequested();
            await call(limit.Token).WaitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && !_stopped.IsCancellationRequested)
        {
            UpnpDiagnostics.Report(e);
            if (_state.Transport != TransportState.NoMediaPresent)
                Set(_state with { Transport = TransportState.Stopped, Failed = true });
            throw new UpnpException(UpnpErrorCode.ActionFailed, "Playback failed");
        }
    }

    private void Set(RendererState state)
    {
        if (state == _state) return;
        _state = state;
        try
        {
            StateChanged?.Invoke(this, state);
        }
        catch (Exception e)
        {
            // A subscriber must not break the renderer.
            UpnpDiagnostics.Report(e);
        }
    }

    private void OnBackend(object? sender, PlaybackStateChangedEventArgs e)
    {
        if (e.State is not (PlaybackState.Ended or PlaybackState.Failed)) return;
        var generation = _generation;
        _commands.Writer.TryWrite(() =>
        {
            // News about media that has been replaced meanwhile is of no interest.
            if (generation == _generation && _state.Transport != TransportState.NoMediaPresent)
                Set(_state with { Transport = TransportState.Stopped, Failed = e.State == PlaybackState.Failed });
            return Task.CompletedTask;
        });
    }

    private async Task RunAsync(Func<Task> command, CancellationToken ct)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await _commands.Writer.WriteAsync(async () =>
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                await command().ConfigureAwait(false);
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
        }, ct).ConfigureAwait(false);
        await done.Task.WaitAsync(ct).ConfigureAwait(false);
    }

    private async Task WorkAsync()
    {
        await foreach (var command in _commands.Reader.ReadAllAsync().ConfigureAwait(false))
            await command().ConfigureAwait(false);
    }
}
