using System.Runtime.InteropServices;
using LibVLCSharp.Shared;
using VlcPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace Upnp.App.MediaPlayer;

/// <summary>A decoded picture: <see cref="Pixels"/> holds rows of BGRA, without gaps.</summary>
public sealed record Frame(int Width, int Height, byte[] Pixels);

/// <summary>
/// Pictures of single places of a film, for the chapter bar: a second player without sound or window, which gets its
/// bytes through an input of its own. Nothing is kept on disk. Not for several calls at once.
/// </summary>
internal sealed class ChapterPictures : IDisposable
{
    private const int Wide = 240;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);

    private readonly LibVLC _vlc;
    private readonly HttpInput _input;
    private readonly VlcPlayer _player;
    // Held here: LibVLC keeps only the function pointers.
    private readonly VlcPlayer.LibVLCVideoLockCb _lockBuffer;
    private readonly VlcPlayer.LibVLCVideoDisplayCb _show;
    private readonly IntPtr _buffer;
    private readonly int _height;
    private volatile TaskCompletionSource<Frame>? _wanted;
    // The first pictures come from the start, before LibVLC has got to the wanted place.
    private long _least;
    private volatile bool _there;

    private ChapterPictures(LibVLC vlc, HttpInput input, int height)
    {
        (_vlc, _input, _height) = (vlc, input, height);
        // Room to spare: a decoder may write a few rows past the last one.
        _buffer = Marshal.AllocHGlobal(Wide * 4 * (height + 32));
        _player = new(vlc) { EnableHardwareDecoding = false };
        _lockBuffer = (_, planes) =>
        {
            Marshal.WriteIntPtr(planes, _buffer);
            return IntPtr.Zero;
        };
        _show = (_, _) =>
        {
            if (!_there || _wanted is not { Task.IsCompleted: false } wanted) return;
            var pixels = new byte[Wide * 4 * _height];
            Marshal.Copy(_buffer, pixels, 0, pixels.Length);
            wanted.TrySetResult(new(Wide, _height, pixels));
        };
        _player.SetVideoFormat("RV32", Wide, (uint)height, Wide * 4);
        _player.SetVideoCallbacks(_lockBuffer, null, _show);
        _player.TimeChanged += (_, e) =>
        {
            if (e.Time >= Volatile.Read(ref _least)) _there = true;
        };
    }

    /// <param name="width">Of the film's picture, for the shape of the small ones; 0 when unknown.</param>
    public static async Task<ChapterPictures> OpenAsync(LibVLC vlc, Uri uri, uint width, uint height,
        CancellationToken ct) =>
        new(vlc, await HttpInput.OpenAsync(uri, ct).ConfigureAwait(false),
            width == 0 || height == 0 ? 136 : Math.Clamp((int)(Wide * height / width) & ~1, 2, Wide * 2));

    /// <summary>The picture at <paramref name="at"/>; null when none comes.</summary>
    public async Task<Frame?> TakeAsync(TimeSpan at, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var wanted = new TaskCompletionSource<Frame>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var media = new Media(_vlc, _input);
        if (_input.Demux is { } demux) media.AddOption(":demux=" + demux);
        media.AddOption(":no-audio");
        media.AddOption(":no-spu");
        media.AddOption(FormattableString.Invariant($":start-time={at.TotalSeconds:0.###}"));
        // A key frame before the place is near enough.
        Volatile.Write(ref _least, (long)at.TotalMilliseconds - 500);
        _there = false;
        _wanted = wanted;
        // A read that hangs is ended for good: the input is not used again after that.
        await using var abort = ct.Register(_input.Cancel);
        try
        {
            if (!_player.Play(media)) return null;
            return await wanted.Task.WaitAsync(Patience, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return null;
        }
        finally
        {
            _wanted = null;
            // Off this thread: stopping waits for LibVLC's own.
            await Task.Run(_player.Stop, CancellationToken.None).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        _input.Cancel();
        _player.Stop();
        _player.Dispose();
        _input.Dispose();
        Marshal.FreeHGlobal(_buffer);
    }
}
