namespace Upnp.App.MediaPlayer;

/// <summary>A choice of a track; -1 is none.</summary>
public sealed record TrackChoice(int Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// The sound and subtitle tracks of what plays. A matter of this window only: UPnP knows no action for them, so
/// controllers neither see nor choose them.
/// </summary>
public interface ITracks
{
    /// <summary>"No subtitles" and the tracks, or nothing when there are none.</summary>
    IReadOnlyList<TrackChoice> Subtitles { get; }
    int Subtitle { get; }

    /// <summary>The sound tracks, or nothing when there is no choice.</summary>
    IReadOnlyList<TrackChoice> AudioTracks { get; }
    int AudioTrack { get; }

    event EventHandler? Changed;
    void SelectSubtitle(int id);
    void SelectAudioTrack(int id);
}
