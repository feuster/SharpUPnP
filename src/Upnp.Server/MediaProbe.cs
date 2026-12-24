namespace Upnp.Server;

/// <summary>Details of an audio or video file.</summary>
/// <param name="Duration">Play time.</param>
/// <param name="Resolution">Width and height, such as 1920x1080.</param>
public sealed record MediaDetails(TimeSpan? Duration = null, string? Resolution = null);

/// <summary>Reads what the built-in readers do not find.</summary>
public interface IMediaProbe
{
    /// <summary>Names the reader and its version. Cached files are read again when it changes.</summary>
    string Identity { get; }

    /// <summary>What the content says about itself, or null. It is positioned at the start and can seek.</summary>
    MediaDetails? Probe(Stream content);
}
