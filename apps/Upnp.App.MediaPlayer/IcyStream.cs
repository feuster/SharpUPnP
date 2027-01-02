using System.Globalization;
using System.Text;

namespace Upnp.App.MediaPlayer;

/// <summary>What a station says about itself while it plays.</summary>
public interface IStreamTitle
{
    /// <summary>What the station says is heard now; empty when it says nothing.</summary>
    string StreamTitle { get; }

    /// <summary>What plays has no picture, by the type its server gives it.</summary>
    bool SoundOnly { get; }

    event EventHandler? StreamTitleChanged;
}

/// <summary>
/// A radio stream without the blocks that lie between its sound (ICY): after every <c>interval</c> bytes of sound a
/// length in units of 16 bytes and then that much text.
/// </summary>
internal sealed class IcyStream(Stream inner, int interval, Action<string, long> titled) : Stream
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private readonly byte[] _text = new byte[255 * 16];
    private readonly int _interval = interval;
    private int _left = interval;
    private long _sound;

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        if (_left == 0)
        {
            var one = new byte[1];
            if (await inner.ReadAsync(one, ct).ConfigureAwait(false) == 0) return 0;
            var length = one[0] * 16;
            if (length > 0)
            {
                await inner.ReadExactlyAsync(_text.AsMemory(0, length), ct).ConfigureAwait(false);
                if (Title(_text.AsSpan(0, length)) is { } title) titled(title, _sound);
            }
            _left = _interval;
        }
        var read = await inner.ReadAsync(buffer[..Math.Min(buffer.Length, _left)], ct).ConfigureAwait(false);
        _left -= read;
        _sound += read;
        return read;
    }

    /// <summary>The song of a block; null when the block names none.</summary>
    internal static string? Title(ReadOnlySpan<byte> block)
    {
        string text;
        try
        {
            text = Utf8.GetString(block);
        }
        catch (DecoderFallbackException)
        {
            text = Encoding.Latin1.GetString(block);
        }
        const string Start = "StreamTitle='";
        var from = text.IndexOf(Start, StringComparison.Ordinal);
        if (from < 0) return null;
        from += Start.Length;
        // A song may hold an apostrophe: only one before a semicolon ends it.
        var to = text.IndexOf("';", from, StringComparison.Ordinal);
        return to < 0 ? null : ViewModels.Text.Clean(text[from..to]).Trim();
    }

    /// <summary>Bytes of sound a second, from <c>icy-br</c> (kilobits, possibly several); 0 when unknown.</summary>
    internal static int BytesPerSecond(string? bitrate) =>
        int.TryParse(bitrate?.Split(',')[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var kilobits)
            && kilobits is > 0 and <= 10_000 ? kilobits * 125 : 0;

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }
}
