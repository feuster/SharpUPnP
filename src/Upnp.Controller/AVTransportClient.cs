using Upnp.Core;

namespace Upnp.Controller;

/// <summary>Where a renderer is in its track; null when it does not say.</summary>
/// <param name="Position">Time played.</param>
/// <param name="Duration">Length of the track.</param>
/// <param name="Uri">What is loaded.</param>
public sealed record PlaybackPosition(TimeSpan? Position, TimeSpan? Duration, string? Uri);

/// <summary>Controls playback of a renderer.</summary>
public interface IAVTransportClient
{
    /// <summary>Loads a media URL; the item gives the renderer title and type.</summary>
    Task SetUriAsync(Uri uri, DidlItem? metadata, CancellationToken ct);

    /// <summary>Starts or resumes.</summary>
    Task PlayAsync(CancellationToken ct);

    /// <summary>Pauses; optional, some renderers refuse.</summary>
    Task PauseAsync(CancellationToken ct);

    /// <summary>Stops.</summary>
    Task StopAsync(CancellationToken ct);

    /// <summary>Jumps to a time in the track.</summary>
    Task SeekAsync(TimeSpan position, CancellationToken ct);

    /// <summary>Next track.</summary>
    Task NextAsync(CancellationToken ct);

    /// <summary>Previous track.</summary>
    Task PreviousAsync(CancellationToken ct);

    /// <summary>For example PLAYING or STOPPED; empty when the renderer does not say.</summary>
    Task<string> GetStateAsync(CancellationToken ct);

    /// <summary>Position in the track.</summary>
    Task<PlaybackPosition> GetPositionAsync(CancellationToken ct);
}

/// <inheritdoc/>
public sealed class AVTransportClient(RemoteService service) : IAVTransportClient
{
    /// <inheritdoc/>
    public Task SetUriAsync(Uri uri, DidlItem? metadata, CancellationToken ct)
    {
        // A server could make a renderer open local files or shares.
        if (!IsWeb(uri)) throw new InvalidOperationException("Only http and https can be given to a renderer.");
        if (metadata is not null)
            metadata = metadata with
            {
                Resources = [.. metadata.Resources.Where(r => IsWeb(r.Uri))],
                AlbumArtUri = metadata.AlbumArtUri is { } art && IsWeb(art) ? art : null,
            };
        return CallAsync("SetAVTransportURI", ct, ("CurrentURI", uri.AbsoluteUri),
            ("CurrentURIMetaData", metadata is null ? "" : DidlLiteSerializer.Write([metadata])));
    }

    /// <summary>Whether a media URL may be handed to a renderer.</summary>
    public static bool IsWeb(Uri uri) => uri.IsAbsoluteUri && uri.Scheme is "http" or "https";

    /// <inheritdoc/>
    public Task PlayAsync(CancellationToken ct) => CallAsync("Play", ct, ("Speed", "1"));

    /// <inheritdoc/>
    public Task PauseAsync(CancellationToken ct) => CallAsync("Pause", ct);

    /// <inheritdoc/>
    public Task StopAsync(CancellationToken ct) => CallAsync("Stop", ct);

    /// <inheritdoc/>
    public Task SeekAsync(TimeSpan position, CancellationToken ct) =>
        CallAsync("Seek", ct, ("Unit", "REL_TIME"), ("Target", UpnpDuration.Format(position)));

    /// <inheritdoc/>
    public Task NextAsync(CancellationToken ct) => CallAsync("Next", ct);

    /// <inheritdoc/>
    public Task PreviousAsync(CancellationToken ct) => CallAsync("Previous", ct);

    /// <inheritdoc/>
    public async Task<string> GetStateAsync(CancellationToken ct) =>
        (await CallAsync("GetTransportInfo", ct).ConfigureAwait(false))
        .GetValueOrDefault("CurrentTransportState", "");

    /// <inheritdoc/>
    public async Task<PlaybackPosition> GetPositionAsync(CancellationToken ct)
    {
        var reply = await CallAsync("GetPositionInfo", ct).ConfigureAwait(false);
        TimeSpan? Time(string name) =>
            UpnpDuration.TryParse(reply.GetValueOrDefault(name), out var value) ? value : null;
        return new(Time("RelTime"), Time("TrackDuration"),
            reply.GetValueOrDefault("TrackURI") is { Length: > 0 } uri ? uri : null);
    }

    // Every action names the instance first; only instance 0 exists without PrepareForConnection.
    private Task<IReadOnlyDictionary<string, string>> CallAsync(string action, CancellationToken ct,
        params (string Name, string Value)[] arguments) => service.InvokeAsync(action,
        [new("InstanceID", "0"), .. arguments.Select(a => KeyValuePair.Create(a.Name, a.Value))], ct);
}
