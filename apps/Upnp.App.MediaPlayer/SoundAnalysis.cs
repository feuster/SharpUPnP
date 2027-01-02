using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using LibVLCSharp.Shared;
using Upnp.Core;
using VlcPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace Upnp.App.MediaPlayer;

/// <summary>What the visualizer asks of the player.</summary>
public interface ISound
{
    /// <summary>Only while it is wanted is the sound analysed.</summary>
    bool Analyse { set; }

    /// <summary>The levels of what is heard now; false while there are none.</summary>
    bool TryLevels(Span<float> levels);
}

/// <summary>
/// The levels of what the main player plays, taken from a second player which gives its sound to no device: the main
/// one would give its samples only in place of playing them.
/// </summary>
internal sealed class SoundAnalysis : IDisposable
{
    private const int Rate = 44100;
    // About 23 ms apart.
    private const int Step = Spectrum.Samples / 2;
    // Long enough for a second player that runs ahead.
    private const int Kept = 512;

    private readonly VlcPlayer _player;
    private readonly Media _media;
    private readonly MediaInput _input;
    // Held here: LibVLC keeps only the function pointers.
    private readonly VlcPlayer.LibVLCAudioPlayCb _play;
    private readonly float[] _window = new float[Spectrum.Samples];
    private readonly short[] _block = new short[8192];
    private readonly (double At, float[] Levels)[] _ring = new (double, float[])[Kept];
    private readonly Lock _lock = new();
    private readonly double _from;
    private int _filled, _next, _count;
    private long _newest;
    private long _samples;

    /// <param name="input">Its own, which is disposed with it.</param>
    /// <param name="from">The place of the media the input starts to be played at, in seconds; NaN when that is not
    /// known, as for a copy begun in the middle of a stream: then the newest levels count.</param>
    public SoundAnalysis(LibVLC vlc, MediaInput input, string? demux, double from)
    {
        (_input, _from) = (input, from);
        _player = new(vlc);
        _play = OnSamples;
        _player.SetAudioFormat("S16N", Rate, 1);
        _player.SetAudioCallbacks(_play, null, null, null, null);
        _media = new(vlc, input);
        if (demux is not null) _media.AddOption(":demux=" + demux);
        _media.AddOption(":no-video");
        _media.AddOption(":no-spu");
        // As the player does for a station, of which this is the copy.
        if (input is CopiedInput) _media.AddOption(":clock-synchro=0");
        if (from > 0) _media.AddOption(FormattableString.Invariant($":start-time={from:0.###}"));
        _player.Play(_media);
    }

    // A copy waits for its bytes by itself.
    public void Pause(bool pause)
    {
        if (_input is HttpInput) _player.SetPause(pause);
    }

    /// <summary>The place up to which there are levels.</summary>
    public double Reached => _from + Interlocked.Read(ref _samples) / (double)Rate;

    /// <summary>The levels at a place of the media; false when there are none near it.</summary>
    public bool TryAt(double seconds, Span<float> levels)
    {
        lock (_lock)
        {
            if (double.IsNaN(_from)) return Newest(levels);
            // From the newest back: what is asked for is not far behind it.
            for (var i = 1; i <= _count; i++)
            {
                var (at, found) = _ring[(_next - i + Kept) % Kept];
                if (at > seconds) continue;
                if (seconds - at > .25) break;
                found.CopyTo(levels);
                return true;
            }
            // A copy cannot be started anew: where the station's place has jumped, its newest levels still serve.
            return _input is CopiedInput && Newest(levels);
        }
    }

    // While holding _lock.
    private bool Newest(Span<float> levels)
    {
        if (_count == 0 || Stopwatch.GetElapsedTime(_newest).TotalSeconds > .3) return false;
        _ring[(_next - 1 + Kept) % Kept].Levels.CopyTo(levels);
        return true;
    }

    private void OnSamples(IntPtr data, IntPtr samples, uint count, long pts)
    {
        try
        {
            for (var done = 0; done < count;)
            {
                var part = (int)Math.Min(count - done, _block.Length);
                Marshal.Copy(samples + done * sizeof(short), _block, 0, part);
                for (var i = 0; i < part; i++) Add(_block[i] / 32768f);
                done += part;
            }
        }
        catch (Exception e)
        {
            // LibVLC is on the other side: nothing may be thrown into it.
            UpnpDiagnostics.Report(e);
        }
    }

    private void Add(float sample)
    {
        _window[_filled++] = sample;
        Interlocked.Increment(ref _samples);
        if (_filled < Spectrum.Samples) return;
        var levels = new float[Spectrum.Bands];
        Spectrum.Levels(_window, Rate, levels);
        lock (_lock)
        {
            // Of the middle of the window.
            _ring[_next] = (_from + (_samples - Spectrum.Samples / 2) / (double)Rate, levels);
            _next = (_next + 1) % Kept;
            _count = Math.Min(_count + 1, Kept);
            _newest = Stopwatch.GetTimestamp();
        }
        _window.AsSpan(Step).CopyTo(_window);
        _filled = Spectrum.Samples - Step;
    }

    public void Dispose()
    {
        // First: a read that waits would hold up Stop.
        if (_input is CopiedInput copy) copy.Cancel();
        else if (_input is HttpInput own) own.Cancel();
        _player.Stop();
        _player.Dispose();
        _media.Dispose();
        _input.Dispose();
    }
}

/// <summary>
/// The bytes another input reads, for a stream that cannot be asked for twice. The one that reads them is never held
/// up: what does not fit ends the copy.
/// </summary>
internal sealed class CopiedInput : MediaInput
{
    private readonly BlockingCollection<byte[]> _blocks = new(256);
    private readonly CancellationTokenSource _cancelled = new();
    private byte[] _block = [];
    private int _used;

    private readonly string? _middle;

    /// <param name="middle">For a copy begun in the middle of a stream, its reader ("es" or "aac"): it then begins
    /// with the first whole frame.</param>
    public CopiedInput(string? middle = null) => (_middle, CanSeek) = (middle, false);

    private bool _begun;

    public void Add(ReadOnlySpan<byte> bytes)
    {
        if (_blocks.IsAddingCompleted) return;
        if (_middle is not null && !_begun)
        {
            var start = _middle == "aac" ? HttpInput.FirstAacFrame(bytes) : HttpInput.FirstMpegFrame(bytes);
            if (start < 0) return;
            bytes = bytes[start..];
            _begun = true;
        }
        // A gap would make a stream of its own of it.
        if (!_blocks.TryAdd(bytes.ToArray())) _blocks.CompleteAdding();
    }

    public void Cancel() => _cancelled.Cancel();

    public override bool Open(out ulong size)
    {
        size = ulong.MaxValue;
        return true;
    }

    public override int Read(IntPtr buf, uint len)
    {
        if (_used >= _block.Length)
        {
            try
            {
                if (!_blocks.TryTake(out var next, Timeout.Infinite, _cancelled.Token)) return 0;
                (_block, _used) = (next, 0);
            }
            catch (OperationCanceledException)
            {
                return -1;
            }
        }
        var count = (int)Math.Min(len, _block.Length - _used);
        Marshal.Copy(_block, _used, buf, count);
        _used += count;
        return count;
    }

    public override bool Seek(ulong offset) => false;

    public override void Close()
    {
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _cancelled.Cancel();
        base.Dispose(disposing);
    }
}
