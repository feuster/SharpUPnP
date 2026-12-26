using System.Buffers.Binary;
using System.Globalization;
using MetadataExtractor;
using Upnp.Core;
using MetadataExtractor.Formats.Avi;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.QuickTime;
using Directory = MetadataExtractor.Directory;

namespace Upnp.Server;

/// <summary>What a file says about itself. Everything is optional.</summary>
internal sealed record MediaMetadata(string? Title = null, string? Artist = null, string? Album = null,
    string? Genre = null, int? Track = null, string? Date = null, TimeSpan? Duration = null,
    string? Resolution = null, bool HasPicture = false, bool Failed = false, string? AlbumArtist = null, string? Mime = null)
{
    // Tags can be huge, and a page of 500 objects has to stay readable.
    private const int MaxText = 256;
    private const int MaxPicture = 10 * 1024 * 1024;

    /// <summary>Never throws: a broken or half-copied file just has no metadata.</summary>
    /// <remarks>The type is the one the extension stands for; <see cref="Mime"/> is set when the content is of
    /// another.</remarks>
    public static MediaMetadata Read(string path, string mimeType, IMediaProbe? probe = null)
    {
        try
        {
            // Opened by us: others may go on writing, renaming and deleting.
            using var stream = Open(path);
            var head = new byte[MediaSignature.HeadLength];
            var length = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            stream.Position = 0;
            var found = MediaSignature.MimeType(head.AsSpan(0, length), mimeType) ?? mimeType;
            var kind = MediaFormats.KindOf(found);
            var metadata = Read(stream, kind, found);
            if (probe is not null) metadata = Completed(metadata, path, kind, probe);
            return metadata with { Mime = found == mimeType ? null : found };
        }
        catch (Exception e)
        {
            return new(Failed: e is IOException or UnauthorizedAccessException);
        }
    }

    internal static MediaMetadata Read(Stream content, MediaKind kind, string mimeType)
    {
        // MetadataExtractor seeks past every cluster of a Matroska video, which takes seconds on a slow disk, and
        // nothing it finds there is used. Duration and resolution are the probe's.
        if (mimeType is "video/x-matroska" or "video/webm") return new();
        // It would read every chunk of a PNG; the size, all that is used, stands at the start.
        if (mimeType == "image/png") return Png(content);
        using var stream = new WatchedStream(content);
        try
        {
            var metadata = kind == MediaKind.Audio ? Audio(stream, mimeType) : Visual(stream);
            // ATL swallows read errors and returns an empty answer.
            return stream.Broke ? new(Failed: true) : metadata;
        }
        catch (Exception e)
        {
            // Only a file that could not be read is worth another try, not an unknown format.
            return new(Failed: stream.Broke || e is IOException or UnauthorizedAccessException);
        }
    }

    private static MediaMetadata Png(Stream content)
    {
        // Signature, length and name of the first chunk, IHDR, which begins with width and height.
        Span<byte> head = stackalloc byte[24];
        try
        {
            if (content.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) < head.Length
                || !head[12..16].SequenceEqual("IHDR"u8)) return new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(Failed: true);
        }
        var width = BinaryPrimitives.ReadInt32BigEndian(head[16..]);
        var height = BinaryPrimitives.ReadInt32BigEndian(head[20..]);
        return new(Resolution: width > 0 && height > 0 ? $"{width}x{height}" : null);
    }

    private static MediaMetadata Completed(MediaMetadata metadata, string path, MediaKind kind, IMediaProbe probe)
    {
        var complete = metadata.Duration is not null && (kind != MediaKind.Video || metadata.Resolution is not null);
        if (metadata.Failed || kind == MediaKind.Image || complete) return metadata;
        using var file = Open(path);
        var stream = new WatchedStream(file);
        MediaDetails? details = null;
        try
        {
            details = probe.Probe(stream);
        }
        catch (Exception e) when (e is not (IOException or UnauthorizedAccessException))
        {
            // Code from outside: whatever it does, the file is still published.
        }
        if (stream.Broke) return metadata with { Failed = true };
        return metadata with
        {
            Duration = metadata.Duration ?? details?.Duration,
            Resolution = kind == MediaKind.Video ? metadata.Resolution ?? details?.Resolution : metadata.Resolution,
        };
    }

    /// <summary>The first embedded picture of an audio file, or null.</summary>
    public static (byte[] Data, string MimeType)? Picture(string path, string mimeType)
    {
        try
        {
            using var stream = Open(path);
            var picture = new ATL.Track(stream, mimeType).EmbeddedPictures.FirstOrDefault();
            // A picture of this size is no cover, and it would be read for every request.
            // The file names the type: only pictures, or a browser would be handed whatever it says.
            return picture is null || picture.PictureData.Length > MaxPicture || RasterType(picture.MimeType) is not { } type
                ? null
                : (picture.PictureData, type);
        }
        catch (Exception)
        {
            return null;
        }
    }

    // Null for anything that is not a picture made of pixels.
    internal static string? RasterType(string mimeType)
    {
        var type = mimeType.ToLowerInvariant();
        if (type is "image/jpg" or "image/pjpeg") return "image/jpeg";
        return type is "image/jpeg" or "image/png" or "image/gif" or "image/bmp" or "image/webp" or "image/tiff"
            ? type : null;
    }

    private static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static MediaMetadata Audio(Stream stream, string mimeType)
    {
        var track = new ATL.Track(stream, mimeType);
        return new(Text(track.Title), Text(track.Artist), Text(track.Album), Text(track.Genre),
            track.TrackNumber is > 0 and var number ? number : null,
            track.Year is > 0 and < 10000 and var year ? $"{year:0000}-01-01" : null,
            track.DurationMs > 0 ? TimeSpan.FromMilliseconds(track.DurationMs) : null,
            HasPicture: track.EmbeddedPictures.Count > 0, AlbumArtist: Text(track.AlbumArtist));
    }

    private static MediaMetadata Visual(Stream stream)
    {
        var directories = ImageMetadataReader.ReadMetadata(stream);

        // The largest pair wins: a video has a track per stream, a photo may carry a thumbnail.
        var (width, height) = directories
            .Select(d => (Width: Number(d, "Image Width") ?? Number(d, "Width"),
                Height: Number(d, "Image Height") ?? Number(d, "Height")))
            .Where(s => s is { Width: > 0, Height: > 0 })
            .OrderByDescending(s => (long)s.Width!.Value * s.Height!.Value)
            .FirstOrDefault();
        var duration = directories.OfType<QuickTimeMovieHeaderDirectory>().FirstOrDefault()?
            .GetObject(QuickTimeMovieHeaderDirectory.TagDuration) as TimeSpan? ?? AviDuration(directories);
        var taken = directories.OfType<ExifSubIfdDirectory>().FirstOrDefault()?
            .GetDescription(ExifDirectoryBase.TagDateTimeOriginal);
        var date = DateTime.TryParseExact(taken, "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var parsed)
            ? parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : null;

        return new(Date: date, Duration: duration > TimeSpan.Zero ? duration : null,
            Resolution: width > 0 ? $"{width}x{height}" : null);
    }

    // The library has the AVI duration only as text, and counts every full hour twice (MetadataExtractor 2.10.0):
    // 3600 seconds are "02:00:00". The test with long files fails when that changes.
    private static TimeSpan? AviDuration(IReadOnlyList<Directory> directories) =>
        TimeSpan.TryParse(directories.OfType<AviDirectory>().FirstOrDefault()?.GetString(AviDirectory.TagDuration),
            CultureInfo.InvariantCulture, out var duration)
            ? duration - TimeSpan.FromHours((int)duration.TotalHours / 2)
            : null;

    private static int? Number(Directory directory, string name) =>
        directory.Tags.FirstOrDefault(t => t.Name == name) is { } tag && directory.TryGetInt32(tag.Type, out var value)
            ? value
            : null;

    private static string? Text(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Length > MaxText ? value[..MaxText] : value;
}
