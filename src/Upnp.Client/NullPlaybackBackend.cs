using System.Diagnostics;
using Upnp.Core;

namespace Upnp.Client;

/// <summary>Plays nothing, but takes as long as the media would: for devices without output and for tests.</summary>
public sealed class NullPlaybackBackend : IMediaPlaybackBackend
{
    private readonly Lock _lock = new();
    private readonly Timer _end;
    private readonly Stopwatch _running = new();
    private TimeSpan _before;
    private int _volume = 100;
    private bool _mute;

    /// <summary>Creates a silent backend.</summary>
    public NullPlaybackBackend() => _end = new(_ => Ended());

    /// <inheritdoc/>
    public int Volume => _volume;

    /// <inheritdoc/>
    public bool Mute => _mute;

    /// <inheritdoc/>
    public TimeSpan Position
    {
        get
        {
            lock (_lock)
            {
                var position = _before + _running.Elapsed;
                return position > Duration ? Duration.Value : position;
            }
        }
    }

    /// <inheritdoc/>
    public TimeSpan? Duration { get; private set; }

    /// <inheritdoc/>
    public IReadOnlyList<ProtocolInfo> SupportedProtocols { get; } = [.. new[]
    {
        "audio/mpeg", "audio/mp4", "audio/flac", "audio/ogg", "audio/wav", "video/mp4", "video/x-matroska",
        "video/x-msvideo", "video/mpeg", "image/jpeg", "image/png",
    }.Select(mime => new ProtocolInfo("http-get", "*", mime, "*"))];

    /// <inheritdoc/>
    public event EventHandler<PlaybackStateChangedEventArgs>? StateChanged;
    /// <inheritdoc/>
    public event EventHandler<PositionChangedEventArgs>? PositionChanged;
    /// <inheritdoc/>
    public event EventHandler<MetadataChangedEventArgs>? MetadataChanged;
    /// <inheritdoc/>
    public event EventHandler<VolumeChangedEventArgs>? VolumeChanged;

    /// <inheritdoc/>
    public Task LoadAsync(Uri uri, DidlItem? metadata, CancellationToken ct)
    {
        Reset();
        Duration = metadata?.Resources.FirstOrDefault(r => r.Duration > TimeSpan.Zero)?.Duration;
        MetadataChanged?.Invoke(this, new(metadata));
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task PlayAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            _running.Start();
            Schedule();
        }
        StateChanged?.Invoke(this, new(PlaybackState.Playing));
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task PauseAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            _running.Stop();
            _end.Change(Timeout.Infinite, Timeout.Infinite);
        }
        StateChanged?.Invoke(this, new(PlaybackState.Paused));
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task StopAsync(CancellationToken ct)
    {
        Reset();
        StateChanged?.Invoke(this, new(PlaybackState.Stopped));
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task SeekAsync(TimeSpan position, CancellationToken ct)
    {
        lock (_lock)
        {
            _before = position;
            if (_running.IsRunning)
            {
                _running.Restart();
                Schedule();
            }
            else
            {
                _running.Reset();
            }
        }
        PositionChanged?.Invoke(this, new(position));
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task SetVolumeAsync(int percent, CancellationToken ct)
    {
        _volume = percent;
        VolumeChanged?.Invoke(this, new(_volume, _mute));
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task SetMuteAsync(bool mute, CancellationToken ct)
    {
        _mute = mute;
        VolumeChanged?.Invoke(this, new(_volume, _mute));
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => _end.DisposeAsync();

    private void Reset()
    {
        lock (_lock)
        {
            _running.Reset();
            _before = default;
            _end.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    // Under the lock. Without a duration the media never ends by itself.
    private void Schedule()
    {
        if (Duration is not { } duration) return;
        var left = duration - _before - _running.Elapsed;
        _end.Change((long)Math.Clamp(left.TotalMilliseconds, 0, int.MaxValue), Timeout.Infinite);
    }

    private void Ended()
    {
        lock (_lock)
        {
            if (!_running.IsRunning) return;
            // A callback that was on its way when the position moved, or a timer that is early.
            if (Duration - _before - _running.Elapsed > TimeSpan.FromMilliseconds(20))
            {
                Schedule();
                return;
            }
            _running.Reset();
            _before = default;
        }
        StateChanged?.Invoke(this, new(PlaybackState.Ended));
    }
}
