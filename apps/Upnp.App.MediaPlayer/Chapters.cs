namespace Upnp.App.MediaPlayer;

/// <summary>A place of the film the chapter bar offers: its second, and the chapter's name or empty.</summary>
public sealed record ChapterMark(double Start, string Title);

/// <summary>
/// The places of what plays and their pictures. A matter of this window only, like <see cref="ITracks"/>.
/// </summary>
public interface IChapters
{
    /// <summary>Empty when there is nothing to offer.</summary>
    IReadOnlyList<ChapterMark> Marks { get; }

    event EventHandler? MarksChanged;

    /// <summary>The picture at this second; null when there is none. Cancelled when something else is played.</summary>
    Task<Frame?> PictureAsync(double second, CancellationToken ct);
}

public static class ChapterMarks
{
    private const int Step = 300;

    /// <summary>The film's chapters when it has more than one, else a place every five minutes.</summary>
    public static IReadOnlyList<ChapterMark> From(IEnumerable<ChapterMark> chapters, double seconds)
    {
        if (seconds <= 0) return [];
        var within = chapters.Where(c => c.Start < seconds).ToList();
        if (within.Count > 1) return within;
        return seconds > Step
            ? [.. Enumerable.Range(0, (int)Math.Ceiling(seconds / Step)).Select(i => new ChapterMark(i * Step, ""))]
            : [];
    }
}
