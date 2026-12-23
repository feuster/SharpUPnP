using System.Globalization;

namespace Upnp.Controller;

/// <summary>Volume and mute of a renderer. Null when the renderer does not say.</summary>
public interface IRenderingControlClient
{
    /// <summary>Volume 0 to 100.</summary>
    Task<int?> GetVolumeAsync(CancellationToken ct);

    /// <summary>Sets the volume, kept within 0 to 100.</summary>
    Task SetVolumeAsync(int percent, CancellationToken ct);

    /// <summary>Whether sound is off.</summary>
    Task<bool?> GetMuteAsync(CancellationToken ct);

    /// <summary>Turns sound off or on.</summary>
    Task SetMuteAsync(bool mute, CancellationToken ct);
}

/// <inheritdoc/>
public sealed class RenderingControlClient(RemoteService service) : IRenderingControlClient
{
    /// <inheritdoc/>
    public async Task<int?> GetVolumeAsync(CancellationToken ct) =>
        int.TryParse((await CallAsync("GetVolume", ct).ConfigureAwait(false)).GetValueOrDefault("CurrentVolume"),
            NumberStyles.None, CultureInfo.InvariantCulture, out var volume)
            ? Math.Min(volume, 100)
            : null;

    /// <inheritdoc/>
    public Task SetVolumeAsync(int percent, CancellationToken ct) => CallAsync("SetVolume", ct,
        ("DesiredVolume", Math.Clamp(percent, 0, 100).ToString(CultureInfo.InvariantCulture)));

    /// <inheritdoc/>
    public async Task<bool?> GetMuteAsync(CancellationToken ct) =>
        (await CallAsync("GetMute", ct).ConfigureAwait(false)).GetValueOrDefault("CurrentMute") switch
        {
            "1" or "true" or "yes" => true,
            "0" or "false" or "no" => false,
            _ => null,
        };

    /// <inheritdoc/>
    public Task SetMuteAsync(bool mute, CancellationToken ct) =>
        CallAsync("SetMute", ct, ("DesiredMute", mute ? "1" : "0"));

    private Task<IReadOnlyDictionary<string, string>> CallAsync(string action, CancellationToken ct,
        params (string Name, string Value)[] arguments) => service.InvokeAsync(action,
        [
            new("InstanceID", "0"), new("Channel", "Master"),
            .. arguments.Select(a => KeyValuePair.Create(a.Name, a.Value)),
        ], ct);
}
