namespace Upnp.Core;

/// <summary>Tells a media format by the first bytes of a file.</summary>
public static class MediaSignature
{
    /// <summary>How many bytes to look at: one transport stream packet and the start of the next.</summary>
    public const int HeadLength = 197;

    /// <summary>Whether this starts like binary media. Playlists, which refer to other files, are text.</summary>
    public static bool IsMedia(ReadOnlySpan<byte> head)
    {
        if (head.Length < 12) return false;
        ReadOnlySpan<byte> at4 = head[4..8];
        return head.StartsWith("ID3"u8) || head.StartsWith("fLaC"u8) || head.StartsWith("OggS"u8)
            || head.StartsWith("RIFF"u8) || head.StartsWith("FORM"u8) || head.StartsWith("FLV\u0001"u8)
            || head.StartsWith("MAC "u8) || head.StartsWith("wvpk"u8) || head.StartsWith("DSD "u8)
            || head.StartsWith("GIF8"u8) || head.StartsWith("BM"u8)
            || IsMusepack(head) || IsDsdiff(head) || IsTiff(head)
            || head.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47])
            || head.StartsWith((ReadOnlySpan<byte>)[0x30, 0x26, 0xB2, 0x75]) // ASF, WMA, WMV
            || head.StartsWith((ReadOnlySpan<byte>)[0x1A, 0x45, 0xDF, 0xA3]) // Matroska, WebM
            || head.StartsWith((ReadOnlySpan<byte>)[0x00, 0x00, 0x01, 0xBA]) // MPEG program stream
            || head.StartsWith((ReadOnlySpan<byte>)[0x00, 0x00, 0x01, 0xB3]) // MPEG video
            || head.StartsWith((ReadOnlySpan<byte>)[0x0B, 0x77]) // AC-3
            || head.StartsWith((ReadOnlySpan<byte>)[0x7F, 0xFE, 0x80, 0x01]) // DTS
            // MPEG audio, AAC and JPEG; FF FE is the byte order mark of a text.
            || (head[0] == 0xFF && head[1] != 0xFE && (head[1] >= 0xE0 || head[1] == 0xD8))
            // MP4, QuickTime, 3GP
            || at4.SequenceEqual("ftyp"u8) || at4.SequenceEqual("moov"u8) || at4.SequenceEqual("mdat"u8)
            || at4.SequenceEqual("wide"u8) || at4.SequenceEqual("free"u8) || at4.SequenceEqual("skip"u8)
            || IsTransportStream(head);
    }

    /// <summary>The MIME type the first bytes stand for, null when they do not tell.</summary>
    /// <param name="head">The start of the file.</param>
    /// <param name="hint">The type expected, from the file extension for example. It is returned when the format
    /// can hold it: MP4, Ogg or Matroska carry sound as well as video.</param>
    public static string? MimeType(ReadOnlySpan<byte> head, string? hint = null)
    {
        var types = Types(head);
        if (types.Length == 0) return null;
        return hint is not null && types.Contains(hint) ? hint : types[0];
    }

    // What the format can hold; the first is taken when the hint is none of them.
    private static string[] Types(ReadOnlySpan<byte> head)
    {
        if (head.Length < 12) return [];
        ReadOnlySpan<byte> at4 = head[4..8], at8 = head[8..12];
        if (head.StartsWith("fLaC"u8)) return ["audio/flac"];
        if (head.StartsWith("OggS"u8)) return ["audio/ogg", "video/ogg"];
        if (head.StartsWith("RIFF"u8))
        {
            if (at8.SequenceEqual("WAVE"u8)) return ["audio/wav"];
            if (at8.SequenceEqual("AVI "u8)) return ["video/x-msvideo"];
            return at8.SequenceEqual("WEBP"u8) ? ["image/webp"] : [];
        }
        if (head.StartsWith("FORM"u8))
            return at8.SequenceEqual("AIFF"u8) || at8.SequenceEqual("AIFC"u8) ? ["audio/aiff"] : [];
        if (head.StartsWith("FLV\u0001"u8)) return ["video/x-flv"];
        if (head.StartsWith("MAC "u8)) return ["audio/x-ape"];
        if (head.StartsWith("wvpk"u8)) return ["audio/x-wavpack"];
        if (head.StartsWith("DSD "u8)) return ["audio/x-dsf"];
        if (head.StartsWith("GIF8"u8)) return ["image/gif"];
        // Two letters are little to go by: the four reserved bytes after the size are zero.
        if (head.StartsWith("BM"u8)) return head[6..10].IndexOfAnyExcept((byte)0) < 0 ? ["image/bmp"] : [];
        if (head.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47])) return ["image/png"];
        if (head.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])) return ["image/jpeg"];
        if (IsTiff(head)) return ["image/tiff"];
        if (IsMusepack(head)) return ["audio/x-musepack"];
        if (IsDsdiff(head)) return ["audio/x-dff"];
        if (head.StartsWith((ReadOnlySpan<byte>)[0x30, 0x26, 0xB2, 0x75]))
            return ["video/x-ms-asf", "audio/x-ms-wma", "video/x-ms-wmv"];
        if (head.StartsWith((ReadOnlySpan<byte>)[0x1A, 0x45, 0xDF, 0xA3]))
            return ["video/x-matroska", "audio/x-matroska", "video/webm"];
        if (head.StartsWith((ReadOnlySpan<byte>)[0x00, 0x00, 0x01, 0xBA])
            || head.StartsWith((ReadOnlySpan<byte>)[0x00, 0x00, 0x01, 0xB3])) return ["video/mpeg"];
        if (head.StartsWith((ReadOnlySpan<byte>)[0x0B, 0x77])) return ["audio/ac3"];
        if (head.StartsWith((ReadOnlySpan<byte>)[0x7F, 0xFE, 0x80, 0x01])) return ["audio/vnd.dts"];
        // ADTS has no layer; MPEG audio has one.
        if (head[0] == 0xFF && (head[1] & 0xF6) == 0xF0) return ["audio/aac"];
        if (head[0] == 0xFF && head[1] != 0xFE && head[1] >= 0xE0 && (head[1] & 0x06) != 0) return ["audio/mpeg"];
        if (at4.SequenceEqual("ftyp"u8)) return Brand(at8);
        if (at4.SequenceEqual("moov"u8) || at4.SequenceEqual("mdat"u8) || at4.SequenceEqual("wide"u8))
            return ["video/quicktime", "video/mp4", "audio/mp4", "video/3gpp"];
        return IsTransportStream(head) ? ["video/mp2t"] : [];
    }

    private static string[] Brand(ReadOnlySpan<byte> brand)
    {
        // HEIF pictures and picture sequences go by many brands.
        if (brand.StartsWith("hei"u8) || brand.StartsWith("hev"u8)) return ["image/heic", "image/heif"];
        if (brand.SequenceEqual("mif1"u8) || brand.SequenceEqual("msf1"u8)) return ["image/heif", "image/heic", "image/avif"];
        if (brand.SequenceEqual("avif"u8) || brand.SequenceEqual("avis"u8)) return ["image/avif"];
        if (brand.SequenceEqual("M4A "u8) || brand.SequenceEqual("M4B "u8)) return ["audio/mp4", "video/mp4"];
        if (brand.SequenceEqual("qt  "u8)) return ["video/quicktime", "video/mp4", "audio/mp4"];
        if (brand.StartsWith("3g"u8)) return ["video/3gpp", "video/mp4", "audio/mp4"];
        return ["video/mp4", "audio/mp4", "video/quicktime", "video/3gpp"];
    }

    private static bool IsTiff(ReadOnlySpan<byte> head) => head.StartsWith("II*\0"u8) || head.StartsWith("MM\0*"u8);

    // Stream version 8, and version 7 whose next byte is no letter of a text.
    private static bool IsMusepack(ReadOnlySpan<byte> head) =>
        head.StartsWith("MPCK"u8) || (head.StartsWith("MP+"u8) && head[3] < 0x20);

    // The form type follows the eight bytes of the size.
    private static bool IsDsdiff(ReadOnlySpan<byte> head) =>
        head.Length >= 16 && head.StartsWith("FRM8"u8) && head[12..16].SequenceEqual("DSD "u8);

    // Plain and with time codes.
    private static bool IsTransportStream(ReadOnlySpan<byte> head) =>
        (head.Length > 188 && head[0] == 0x47 && head[188] == 0x47)
        || (head.Length > 196 && head[4] == 0x47 && head[196] == 0x47);
}
