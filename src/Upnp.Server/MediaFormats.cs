namespace Upnp.Server;

internal enum MediaKind
{
    Audio,
    Video,
    Image,
}

/// <summary>The files a folder library publishes, chosen by extension. Their content has the last word on the
/// type.</summary>
internal static class MediaFormats
{
    private static readonly Dictionary<string, (string Mime, MediaKind Kind)> Formats =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [".mp3"] = ("audio/mpeg", MediaKind.Audio),
            [".mp2"] = ("audio/mpeg", MediaKind.Audio),
            [".flac"] = ("audio/flac", MediaKind.Audio),
            [".m4a"] = ("audio/mp4", MediaKind.Audio),
            [".m4b"] = ("audio/mp4", MediaKind.Audio),
            [".aac"] = ("audio/aac", MediaKind.Audio),
            [".ogg"] = ("audio/ogg", MediaKind.Audio),
            [".oga"] = ("audio/ogg", MediaKind.Audio),
            [".opus"] = ("audio/ogg", MediaKind.Audio),
            [".wav"] = ("audio/wav", MediaKind.Audio),
            [".aif"] = ("audio/aiff", MediaKind.Audio),
            [".aiff"] = ("audio/aiff", MediaKind.Audio),
            [".wma"] = ("audio/x-ms-wma", MediaKind.Audio),
            [".ape"] = ("audio/x-ape", MediaKind.Audio),
            [".wv"] = ("audio/x-wavpack", MediaKind.Audio),
            [".mpc"] = ("audio/x-musepack", MediaKind.Audio),
            [".dsf"] = ("audio/x-dsf", MediaKind.Audio),
            [".dff"] = ("audio/x-dff", MediaKind.Audio),
            [".mka"] = ("audio/x-matroska", MediaKind.Audio),
            [".ac3"] = ("audio/ac3", MediaKind.Audio),
            [".dts"] = ("audio/vnd.dts", MediaKind.Audio),
            [".mp4"] = ("video/mp4", MediaKind.Video),
            [".m4v"] = ("video/mp4", MediaKind.Video),
            [".mkv"] = ("video/x-matroska", MediaKind.Video),
            [".webm"] = ("video/webm", MediaKind.Video),
            [".avi"] = ("video/x-msvideo", MediaKind.Video),
            [".divx"] = ("video/x-msvideo", MediaKind.Video),
            [".mov"] = ("video/quicktime", MediaKind.Video),
            [".mpg"] = ("video/mpeg", MediaKind.Video),
            [".mpeg"] = ("video/mpeg", MediaKind.Video),
            [".m2v"] = ("video/mpeg", MediaKind.Video),
            [".ts"] = ("video/mp2t", MediaKind.Video),
            [".m2ts"] = ("video/mp2t", MediaKind.Video),
            [".mts"] = ("video/mp2t", MediaKind.Video),
            [".vob"] = ("video/mpeg", MediaKind.Video),
            [".wmv"] = ("video/x-ms-wmv", MediaKind.Video),
            [".asf"] = ("video/x-ms-asf", MediaKind.Video),
            [".flv"] = ("video/x-flv", MediaKind.Video),
            [".3gp"] = ("video/3gpp", MediaKind.Video),
            [".ogv"] = ("video/ogg", MediaKind.Video),
            [".ogm"] = ("video/ogg", MediaKind.Video),
            [".jpg"] = ("image/jpeg", MediaKind.Image),
            [".jpeg"] = ("image/jpeg", MediaKind.Image),
            [".png"] = ("image/png", MediaKind.Image),
            [".gif"] = ("image/gif", MediaKind.Image),
            [".bmp"] = ("image/bmp", MediaKind.Image),
            [".webp"] = ("image/webp", MediaKind.Image),
            [".tif"] = ("image/tiff", MediaKind.Image),
            [".tiff"] = ("image/tiff", MediaKind.Image),
            [".heic"] = ("image/heic", MediaKind.Image),
            [".heif"] = ("image/heif", MediaKind.Image),
            [".avif"] = ("image/avif", MediaKind.Image),
        };

    public static IReadOnlyList<string> MimeTypes { get; } = [.. Formats.Values.Select(f => f.Mime).Distinct()];

    public static MediaKind KindOf(string mimeType) =>
        mimeType.StartsWith("audio/", StringComparison.Ordinal) ? MediaKind.Audio
        : mimeType.StartsWith("video/", StringComparison.Ordinal) ? MediaKind.Video
        : MediaKind.Image;

    public static bool TryGet(string path, out (string Mime, MediaKind Kind) format) =>
        Formats.TryGetValue(Path.GetExtension(path), out format);
}
