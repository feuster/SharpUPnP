using Upnp.Core;

namespace Upnp.Client;

/// <summary>What a playback backend is doing.</summary>
public enum PlaybackState
{
    /// <summary>Not playing.</summary>
    Stopped,
    /// <summary>Playing.</summary>
    Playing,
    /// <summary>Paused.</summary>
    Paused,
    /// <summary>The track is over.</summary>
    Ended,
    /// <summary>The media cannot be played.</summary>
    Failed,
}

/// <summary>A change of what the backend does.</summary>
public sealed class PlaybackStateChangedEventArgs(PlaybackState state) : EventArgs
{
    /// <summary>The new state.</summary>
    public PlaybackState State { get; } = state;
}

/// <summary>Playback moved on.</summary>
public sealed class PositionChangedEventArgs(TimeSpan position) : EventArgs
{
    /// <summary>Time played.</summary>
    public TimeSpan Position { get; } = position;
}

/// <summary>The backend learned about the media.</summary>
public sealed class MetadataChangedEventArgs(DidlItem? metadata) : EventArgs
{
    /// <summary>The media's description.</summary>
    public DidlItem? Metadata { get; } = metadata;
}

/// <summary>Volume or mute changed.</summary>
public sealed class VolumeChangedEventArgs(int percent, bool mute) : EventArgs
{
    /// <summary>Volume 0 to 100.</summary>
    public int Percent { get; } = percent;
    /// <summary>Whether sound is off.</summary>
    public bool Mute { get; } = mute;
}

/// <summary>Plays media. Only the renderer control calls it, one call at a time.</summary>
public interface IMediaPlaybackBackend : IAsyncDisposable
{
    /// <summary>Opens media without starting it.</summary>
    Task LoadAsync(Uri uri, DidlItem? metadata, CancellationToken ct);
    /// <summary>Starts or resumes.</summary>
    Task PlayAsync(CancellationToken ct);
    /// <summary>Pauses.</summary>
    Task PauseAsync(CancellationToken ct);
    /// <summary>Stops and forgets the position.</summary>
    Task StopAsync(CancellationToken ct);
    /// <summary>Jumps within the media.</summary>
    Task SeekAsync(TimeSpan position, CancellationToken ct);
    /// <summary>Sets the volume, 0 to 100.</summary>
    Task SetVolumeAsync(int percent, CancellationToken ct);
    /// <summary>Turns sound off or on.</summary>
    Task SetMuteAsync(bool mute, CancellationToken ct);
    /// <summary>Volume 0 to 100.</summary>
    int Volume { get; }
    /// <summary>Whether sound is off.</summary>
    bool Mute { get; }
    /// <summary>Time played.</summary>
    TimeSpan Position { get; }
    /// <summary>Length of the media, null when unknown.</summary>
    TimeSpan? Duration { get; }
    /// <summary>What can be played.</summary>
    IReadOnlyList<ProtocolInfo> SupportedProtocols { get; }
    /// <summary>Raised for Ended and Failed at least.</summary>
    event EventHandler<PlaybackStateChangedEventArgs>? StateChanged;
    /// <summary>Raised while playing, if the backend can.</summary>
    event EventHandler<PositionChangedEventArgs>? PositionChanged;
    /// <summary>Raised when the media says more about itself.</summary>
    event EventHandler<MetadataChangedEventArgs>? MetadataChanged;
    /// <summary>Raised when the volume changes.</summary>
    event EventHandler<VolumeChangedEventArgs>? VolumeChanged;
}
