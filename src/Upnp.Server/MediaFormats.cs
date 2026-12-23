namespace Upnp.Server;

internal enum MediaKind
{
    Audio,
    Video,
    Image,
}

/// <summary>The files a folder library publishes, by extension.</summary>
internal static class MediaFormats
{
    private static readonly Dictionary<string, (string Mime, MediaKind Kind)> Formats =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [".mp3"] = ("audio/mpeg", MediaKind.Audio),
            [".flac"] = ("audio/flac", MediaKind.Audio),
            [".m4a"] = ("audio/mp4", MediaKind.Audio),
            [".aac"] = ("audio/aac", MediaKind.Audio),
            [".ogg"] = ("audio/ogg", MediaKind.Audio),
            [".opus"] = ("audio/ogg", MediaKind.Audio),
            [".wav"] = ("audio/wav", MediaKind.Audio),
            [".wma"] = ("audio/x-ms-wma", MediaKind.Audio),
            [".mp4"] = ("video/mp4", MediaKind.Video),
            [".m4v"] = ("video/mp4", MediaKind.Video),
            [".mkv"] = ("video/x-matroska", MediaKind.Video),
            [".webm"] = ("video/webm", MediaKind.Video),
            [".avi"] = ("video/x-msvideo", MediaKind.Video),
            [".mov"] = ("video/quicktime", MediaKind.Video),
            [".mpg"] = ("video/mpeg", MediaKind.Video),
            [".mpeg"] = ("video/mpeg", MediaKind.Video),
            [".ts"] = ("video/mp2t", MediaKind.Video),
            [".wmv"] = ("video/x-ms-wmv", MediaKind.Video),
            [".jpg"] = ("image/jpeg", MediaKind.Image),
            [".jpeg"] = ("image/jpeg", MediaKind.Image),
            [".png"] = ("image/png", MediaKind.Image),
            [".gif"] = ("image/gif", MediaKind.Image),
            [".bmp"] = ("image/bmp", MediaKind.Image),
            [".webp"] = ("image/webp", MediaKind.Image),
        };

    public static IReadOnlyList<string> MimeTypes { get; } = [.. Formats.Values.Select(f => f.Mime).Distinct()];

    public static bool TryGet(string path, out (string Mime, MediaKind Kind) format) =>
        Formats.TryGetValue(Path.GetExtension(path), out format);
}
