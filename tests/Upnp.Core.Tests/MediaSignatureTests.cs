using System.Text;
using Xunit;

namespace Upnp.Core.Tests;

public class MediaSignatureTests
{
    // Written as Latin-1 text, so that every byte can be given.
    private static byte[] Head(string start) => [.. Encoding.Latin1.GetBytes(start), .. new byte[20]];

    [Theory]
    [InlineData("RIFF\0\0\0\0WAVE", "audio/mpeg", "audio/wav")]
    [InlineData("fLaC", "audio/mpeg", "audio/flac")]
    [InlineData("\u0089PNG", "image/jpeg", "image/png")]
    [InlineData("\u00FF\u00D8\u00FF", "image/png", "image/jpeg")]
    [InlineData("\0\0\0\u0018ftypheic", "video/mp4", "image/heic")]
    [InlineData("\0\0\0\u0018ftypM4A ", "audio/mpeg", "audio/mp4")]
    // Sound or video in the same container: the extension stays right.
    [InlineData("\0\0\0\u0018ftypisom", "audio/mp4", "audio/mp4")]
    [InlineData("\0\0\0\u0018ftypisom", "video/mp4", "video/mp4")]
    [InlineData("OggS", "video/ogg", "video/ogg")]
    [InlineData("OggS", "audio/mpeg", "audio/ogg")]
    [InlineData("\u001AE\u00DF\u00A3", "video/webm", "video/webm")]
    // Rightly named files must keep their type.
    [InlineData("\0\0\0\u0018ftypmsf1", "image/heif", "image/heif")]
    [InlineData("\0\0\0\u0018ftyphevc", "image/heic", "image/heic")]
    [InlineData("\0\0\0\u0018ftypqt  ", "video/quicktime", "video/quicktime")]
    [InlineData("\0\0\0\u0018ftyp3gp4", "video/3gpp", "video/3gpp")]
    [InlineData("0&\u00B2u", "audio/x-ms-wma", "audio/x-ms-wma")]
    [InlineData("\u00FF\u00FB", "audio/mpeg", "audio/mpeg")]
    [InlineData("\u00FF\u00F1", "audio/aac", "audio/aac")]
    public void The_signature_corrects_a_wrong_hint(string start, string hint, string expected) =>
        Assert.Equal(expected, MediaSignature.MimeType(Head(start), hint));

    [Theory]
    // An ID3 tag can stand before several formats; the others are unknown.
    [InlineData("ID3")]
    [InlineData("FRM8")]
    [InlineData("plain text")]
    [InlineData("\u00FF\u00FE")]
    public void An_unclear_start_says_nothing(string start) =>
        Assert.Null(MediaSignature.MimeType(Head(start), "audio/x-dff"));

    [Theory]
    [InlineData("MPCK", "audio/x-musepack")]
    [InlineData("MP+\u0007", "audio/x-musepack")]
    [InlineData("FRM8\0\0\0\0\0\0\u0010\0DSD ", "audio/x-dff")]
    [InlineData("II*\0", "image/tiff")]
    [InlineData("MM\0*", "image/tiff")]
    public void Every_published_format_without_text_in_it_is_known(string start, string expected)
    {
        Assert.True(MediaSignature.IsMedia(Head(start)));
        Assert.Equal(expected, MediaSignature.MimeType(Head(start)));
    }

    [Theory]
    [InlineData("#EXTM3U")]
    [InlineData("[playlist]")]
    [InlineData("<?xml version=")]
    [InlineData("MPC is a text")]
    [InlineData("FRM8 is a text, too")]
    public void A_playlist_or_other_text_stays_refused(string start) => Assert.False(MediaSignature.IsMedia(Head(start)));

    [Fact]
    public void A_text_is_not_media()
    {
        Assert.False(MediaSignature.IsMedia(Head("#EXTM3U")));
        Assert.True(MediaSignature.IsMedia(Head("fLaC")));
    }
}
