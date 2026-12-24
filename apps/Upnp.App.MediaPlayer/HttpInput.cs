using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using LibVLCSharp.Shared;
using Upnp.Core;

namespace Upnp.App.MediaPlayer;

/// <summary>
/// Hands LibVLC the bytes of a web resource. LibVLC must not fetch it itself: it follows redirects to local files
/// and network shares.
/// </summary>
internal sealed class HttpInput : MediaInput
{
    private static readonly TimeSpan Answer = TimeSpan.FromSeconds(20);

    // Redirects stay within http and https: the handler follows nothing else.
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        UseProxy = false,
        UseCookies = false,
        MaxAutomaticRedirections = 5,
    })
    { Timeout = Timeout.InfiniteTimeSpan };

    private readonly Uri _uri;
    private readonly CancellationTokenSource _cancelled = new();
    private HttpResponseMessage? _response;
    private Stream? _stream;
    private byte[] _buffer = [];
    // The checked first bytes that LibVLC has not had yet.
    private ReadOnlyMemory<byte> _head;
    private long? _length;
    // Bytes before the first frame of a radio stream, which LibVLC is not given.
    private int _skip;
    private long _offset;

    private HttpInput(Uri uri) => _uri = uri;

    /// <summary>Asks for the resource; what the server does not deliver fails here.</summary>
    public static async Task<HttpInput> OpenAsync(Uri uri, CancellationToken ct)
    {
        var input = new HttpInput(uri);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Answer);
            await input.RequestAsync(0, limit.Token).ConfigureAwait(false);
            // Before LibVLC gets the input: it asks once whether it can seek.
            input.CanSeek = input._length is not null;
            return input;
        }
        catch (Exception e)
        {
            input.Dispose();
            if (ct.IsCancellationRequested) throw;
            throw new IOException("The media cannot be fetched.", e);
        }
    }

    /// <summary>The reader LibVLC has to use; null when it may choose by the content.</summary>
    public string? Demux { get; private set; }

    /// <summary>The bytes stopped coming before the end.</summary>
    public bool Broken { get; private set; }

    /// <summary>Ends a read that LibVLC is waiting in.</summary>
    public void Cancel() => _cancelled.Cancel();

    public override bool Open(out ulong size)
    {
        size = _length is { } length ? (ulong)length : ulong.MaxValue;
        return _offset == 0 && _stream is not null || Move(0);
    }

    public override int Read(IntPtr buf, uint len)
    {
        var wanted = (int)Math.Min(len, 256 * 1024);
        if (_head.Length > 0)
        {
            var count = Math.Min(wanted, _head.Length);
            Marshal.Copy(_head[..count].ToArray(), 0, buf, count);
            _head = _head[count..];
            _offset += count;
            return count;
        }
        if (_buffer.Length < wanted) _buffer = new byte[wanted];
        if (Broken) return 0;
        // Twice: a long pause can make the server drop the connection.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                // A server that vanishes leaves the connection open and silent.
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(_cancelled.Token);
                limit.CancelAfter(Answer);
                var read = _stream!.ReadAsync(_buffer.AsMemory(0, wanted), limit.Token).AsTask()
                    .GetAwaiter().GetResult();
                if (read > 0)
                {
                    Marshal.Copy(_buffer, 0, buf, read);
                    _offset += read;
                    return read;
                }
                if (_length is null || _offset >= _length) return 0;
            }
            catch (Exception e)
            {
                if (_cancelled.IsCancellationRequested) return -1;
                UpnpDiagnostics.Report(e);
            }
            if (!Move(_offset)) break;
        }
        // Not -1: LibVLC would ask again at once, for ever.
        Broken = true;
        return 0;
    }

    public override bool Seek(ulong offset) => (long)offset == _offset && _stream is not null || Move((long)offset);

    // Also called between two plays of the same media: the connection stays until disposal.
    public override void Close()
    {
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cancelled.Cancel();
            _response?.Dispose();
        }
        base.Dispose(disposing);
    }

    private bool Move(long offset)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(_cancelled.Token);
            limit.CancelAfter(Answer);
            RequestAsync(offset, limit.Token).GetAwaiter().GetResult();
            return true;
        }
        catch (Exception e)
        {
            // LibVLC is on the other side: nothing may be thrown into it.
            if (!_cancelled.IsCancellationRequested) UpnpDiagnostics.Report(e);
            return false;
        }
    }

    private async Task RequestAsync(long offset, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _uri);
        if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset + _skip, null);
        var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode || (offset > 0 && response.StatusCode != HttpStatusCode.PartialContent))
        {
            response.Dispose();
            throw new IOException($"The server answered {(int)response.StatusCode}.");
        }
        // Only an accepted answer replaces the one that is being read.
        var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        if (offset != 0)
        {
            Take(response, stream, offset);
            return;
        }
        _length = response.Content.Headers.ContentLength;

        // Every time the start is read: LibVLC picks the format by it, and a playlist would lead it anywhere.
        var head = new byte[HeadLength];
        var read = await stream.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct)
            .ConfigureAwait(false);
        var type = response.Content.Headers.ContentType?.MediaType ?? "";
        var radio = -1;
        if (!IsMedia(head.AsSpan(0, read)))
        {
            // Internet radio starts wherever the broadcast is.
            if (type == "audio/mpeg")
            {
                Array.Resize(ref head, RadioHeadLength);
                read += await stream.ReadAtLeastAsync(head.AsMemory(read), head.Length - read,
                    throwOnEndOfStream: false, ct).ConfigureAwait(false);
                radio = FirstMpegFrame(head.AsSpan(0, read));
            }
            if (radio < 0)
            {
                response.Dispose();
                throw new IOException("The content is not a known media format.");
            }
        }
        _skip = Math.Max(0, radio);
        _length -= _skip;
        Take(response, stream, 0);
        _head = head.AsMemory(_skip, read - _skip);
        // LibVLC skips an ID3 tag and then picks a reader, also one for playlists: it must not choose.
        if (radio >= 0)
            Demux = "es";
        else if (head.AsSpan().StartsWith("ID3"u8))
            Demux = type.Contains("flac", StringComparison.Ordinal) ? "flac" : "es";
        // LibVLC's own MP4 reader reports no time for sound that does not come from a file.
        else if (head.AsSpan(4, 4).SequenceEqual("ftyp"u8) && (type.StartsWith("audio/", StringComparison.Ordinal)
            || head.AsSpan(8, 4).SequenceEqual("M4A "u8) || head.AsSpan(8, 4).SequenceEqual("M4B "u8)))
            Demux = "avformat";
    }

    private void Take(HttpResponseMessage response, Stream stream, long offset)
    {
        _response?.Dispose();
        (_response, _stream, _head, _offset) = (response, stream, default, offset);
        Broken = false;
    }

    // Room for a partial frame and two whole ones.
    private const int RadioHeadLength = 6000;

    // Where two MPEG audio frames (layer III) follow each other, each where the header before says; -1 if nowhere.
    private static int FirstMpegFrame(ReadOnlySpan<byte> data)
    {
        for (var start = 0; start < data.Length - 4; start++)
        {
            var length = FrameLength(data[start..]);
            if (length > 0 && start + length + 4 <= data.Length && FrameLength(data[(start + length)..]) > 0)
                return start;
        }
        return -1;
    }

    // 0 when this is no frame header.
    private static int FrameLength(ReadOnlySpan<byte> h)
    {
        if (h.Length < 4 || h[0] != 0xFF || (h[1] & 0xE0) != 0xE0) return 0;
        var version = (h[1] >> 3) & 3;
        int bitrateIndex = h[2] >> 4, rateIndex = (h[2] >> 2) & 3;
        if (version == 1 || ((h[1] >> 1) & 3) != 1 || bitrateIndex is 0 or 15 || rateIndex == 3) return 0;
        var first = version == 3;
        ReadOnlySpan<int> bitrates = first
            ? [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320]
            : [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
        var rate = new[] { 44100, 48000, 32000 }[rateIndex] >> (first ? 0 : version == 2 ? 1 : 2);
        return (first ? 144 : 72) * bitrates[bitrateIndex] * 1000 / rate + ((h[2] >> 1) & 1);
    }

    // One transport stream packet and the start of the next.
    private const int HeadLength = 197;

    // Binary signatures only. Playlists, which refer to other files, are text.
    private static bool IsMedia(ReadOnlySpan<byte> head)
    {
        if (head.Length < 12) return false;
        ReadOnlySpan<byte> at4 = head[4..8];
        return head.StartsWith("ID3"u8) || head.StartsWith("fLaC"u8) || head.StartsWith("OggS"u8)
            || head.StartsWith("RIFF"u8) || head.StartsWith("FORM"u8) || head.StartsWith("FLV\u0001"u8)
            || head.StartsWith("MAC "u8) || head.StartsWith("wvpk"u8) || head.StartsWith("DSD "u8)
            || head.StartsWith("GIF8"u8) || head.StartsWith("BM"u8)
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
            // Transport streams, plain and with time codes.
            || (head.Length > 188 && head[0] == 0x47 && head[188] == 0x47)
            || (head.Length > 196 && head[4] == 0x47 && head[196] == 0x47);
    }
}
