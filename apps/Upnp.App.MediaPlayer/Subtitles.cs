namespace Upnp.App.MediaPlayer;

/// <summary>A choice of subtitles; -1 is none.</summary>
public sealed record SubtitleChoice(int Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// The subtitle tracks of what plays. A matter of this window only: UPnP knows no action for it, so controllers
/// neither see nor choose them.
/// </summary>
public interface ISubtitles
{
    /// <summary>"No subtitles" and the tracks, or nothing when there are none.</summary>
    IReadOnlyList<SubtitleChoice> Choices { get; }
    int Selected { get; }
    event EventHandler? Changed;
    void Select(int id);
}
