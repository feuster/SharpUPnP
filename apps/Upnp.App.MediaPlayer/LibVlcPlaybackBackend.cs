using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using LibVLCSharp.Shared;
using Upnp.Client;
using Upnp.Core;
using VlcPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace Upnp.App.MediaPlayer;

/// <summary>LibVLC cannot be loaded.</summary>
public sealed class LibVlcMissingException(Exception inner) : Exception(
    OperatingSystem.IsWindows()
        ? "LibVLC could not be loaded."
        : "LibVLC is missing. Install libvlc5, vlc-plugin-base and vlc-plugin-video-output.", inner);

/// <summary>Plays through LibVLC. <see cref="Player"/> is what a video view shows.</summary>
public sealed class LibVlcPlaybackBackend : IMediaPlaybackBackend, ITracks, IChapters, ISound, IStreamTitle
{
    private readonly LibVLC _vlc;
    private readonly Lock _lock = new();
    private Media? _media;
    private HttpInput? _input;
    // For an HLS stream, in place of the input.
    private HlsRelay? _relay;
    private Uri? _uri;
    // The second player for the chapter bar's pictures, used by one request at a time.
    private readonly SemaphoreSlim _taking = new(1);
    private ChapterPictures? _pictures;
    private CancellationToken _picturesOf;
    // Cancelled with every end of what is played.
    private CancellationTokenSource _film = new();
    private volatile bool _buffering;
    // The levels of what is played, for the visualizer.
    private volatile SoundAnalysis? _sound;
    private bool _analyse, _soundStarting;
    private long _soundTried;
    // Starts of the analysis since the last levels it gave.
    private volatile int _soundFailed;
    // When LibVLC last told the time, and whether it runs on from there.
    private long _told;
    private volatile bool _running;
    // Read without the lock, which is held while LibVLC stops.
    private long _time;
    private long _length;
    private TaskCompletionSource? _starting;
    private volatile int _session;
    private bool _started;
    private bool _disposed;
    // Off until chosen: LibVLC would show a default or forced track by itself.
    private int _subtitle = -1;
    // -1 until one is chosen: LibVLC picks the sound by itself.
    private int _audio = -1;

    static LibVlcPlaybackBackend()
    {
        // Without the development package there is no libvlc.so, only the versioned one.
        if (OperatingSystem.IsLinux())
            NativeLibrary.SetDllImportResolver(typeof(LibVLC).Assembly, Resolve);
    }

    public LibVlcPlaybackBackend() : this([])
    {
    }

    public LibVlcPlaybackBackend(params string[] options)
    {
        try
        {
            // Named: a single-file program has no assembly folder to search from.
            var shipped = Path.Combine(AppContext.BaseDirectory, "libvlc",
                "win-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant());
            LibVLCSharp.Shared.Core.Initialize(Directory.Exists(shipped) ? shipped : null);
            // A picture stays until something else is played.
            _vlc = new(["--image-duration=-1", "--no-video-title-show", .. options]);
        }
        catch (Exception e) when (e is DllNotFoundException or VLCException)
        {
            throw new LibVlcMissingException(e);
        }
        Player = new(_vlc) { EnableHardwareDecoding = true };

        // LibVLC raises these on its own threads, where calling back into it can deadlock.
        // Tracks appear, and LibVLC selects one, also after playing has begun.
        Player.ESAdded += (_, e) => { if (e.Type != TrackType.Video) Later(ReadTracks); else Later(ReadMarks); };
        Player.Buffering += (_, e) => _buffering = e.Cache < 100;
        Player.ESDeleted += (_, e) => { if (e.Type != TrackType.Video) Later(ReadTracks); };
        Player.ESSelected += (_, e) => { if (e.Type != TrackType.Video) Later(ReadTracks); };
        Player.Playing += (_, _) =>
        {
            _starting?.TrySetResult();
            Later(() =>
            {
                lock (_lock) Apply();
                ReadMarks();
            });
        };
        Player.EncounteredError += (_, _) =>
        {
            if (_starting?.TrySetException(new IOException("The media cannot be played.")) != true)
                Later(() => StateChanged?.Invoke(this, new(PlaybackState.Failed)));
        };
        Player.EndReached += (_, _) =>
        {
            // LibVLC calls it an end also when the bytes stopped coming or never made sense.
            var state = _input?.Broken == true || Volatile.Read(ref _time) <= 0
                ? PlaybackState.Failed : PlaybackState.Ended;
            if (_starting?.TrySetException(new IOException("The media ended before it played.")) != true)
                Later(() => StateChanged?.Invoke(this, new(state)));
        };
        Player.Playing += (_, _) => _running = true;
        Player.Paused += (_, _) => _running = false;
        Player.Stopped += (_, _) => _running = false;
        Player.EndReached += (_, _) => _running = false;
        Player.TimeChanged += (_, e) =>
        {
            Volatile.Write(ref _told, Stopwatch.GetTimestamp());
            Volatile.Write(ref _time, e.Time);
            Later(() => PositionChanged?.Invoke(this, new(Position)));
            Later(ReadTitle);
        };
        Player.LengthChanged += (_, e) =>
        {
            Volatile.Write(ref _length, e.Length);
            Later(ReadMarks);
            Later(() => PositionChanged?.Invoke(this, new(Position)));
        };
    }

    /// <summary>The player a video view is attached to.</summary>
    public VlcPlayer Player { get; }

    public int Volume { get; private set; } = 100;
    public bool Mute { get; private set; }

    public TimeSpan Position => TimeSpan.FromMilliseconds(Math.Max(0, Volatile.Read(ref _time)));

    public TimeSpan? Duration =>
        Volatile.Read(ref _length) is > 0 and var length ? TimeSpan.FromMilliseconds(length) : null;

    public IReadOnlyList<ProtocolInfo> SupportedProtocols { get; } = [.. new[]
    {
        "audio/mpeg", "audio/mp4", "audio/aac", "audio/flac", "audio/x-flac", "audio/ogg", "audio/opus",
        "audio/wav", "audio/x-wav", "audio/x-ms-wma", "audio/aiff", "video/mp4", "video/x-matroska", "video/webm",
        "video/x-msvideo", "video/avi", "video/mpeg", "video/mp2t", "video/quicktime", "video/x-ms-wmv",
        "video/x-flv", "video/3gpp", "application/vnd.apple.mpegurl", "application/x-mpegurl", "image/jpeg", "image/png", "image/gif", "image/bmp",
    }.Select(mime => new ProtocolInfo("http-get", "*", mime, "*"))];

    public event EventHandler<PlaybackStateChangedEventArgs>? StateChanged;
    public event EventHandler<PositionChangedEventArgs>? PositionChanged;
    public event EventHandler<MetadataChangedEventArgs>? MetadataChanged { add { } remove { } }
    public event EventHandler<VolumeChangedEventArgs>? VolumeChanged;

    public IReadOnlyList<TrackChoice> Subtitles { get; private set; } = [];
    public int Subtitle => _subtitle;
    public IReadOnlyList<TrackChoice> AudioTracks { get; private set; } = [];
    public int AudioTrack { get; private set; } = -1;
    public event EventHandler? Changed;

    public void SelectSubtitle(int id)
    {
        lock (_lock)
        {
            if (_disposed) return;
            _subtitle = id;
            if (_started) Player.SetSpu(id);
        }
    }

    public void SelectAudioTrack(int id)
    {
        lock (_lock)
        {
            if (_disposed) return;
            _audio = AudioTrack = id;
            if (_started) Player.SetAudioTrack(id);
        }
    }

    private void ReadTracks()
    {
        lock (_lock)
        {
            if (_disposed || !_started) return;
            if (Player.Spu != _subtitle) Player.SetSpu(_subtitle);
            if (_audio >= 0 && Player.AudioTrack != _audio) Player.SetAudioTrack(_audio);
            var tracks = Player.SpuDescription.Where(t => t.Id >= 0)
                .Select(t => new TrackChoice(t.Id, t.Name)).ToList();
            // A channel with spare streams lists each of its subtitles once more. In a file two of one name differ.
            if (_relay is not null) tracks = [.. tracks.DistinctBy(t => t.Name)];
            List<TrackChoice> subtitles = tracks.Count == 0 ? [] : [new(-1, L.T("No subtitles")), .. tracks];
            List<TrackChoice> sounds = [.. Player.AudioTrackDescription.Where(t => t.Id >= 0)
                .Select(t => new TrackChoice(t.Id, t.Name))];
            if (sounds.Count < 2) sounds = [];
            var sound = _audio >= 0 ? _audio : Player.AudioTrack;
            // Told only of a change: a list that is filled again loses what was chosen in it.
            if (subtitles.SequenceEqual(Subtitles) && sounds.SequenceEqual(AudioTracks) && sound == AudioTrack) return;
            // The same list stays the same object, so that its choice does, too.
            if (!subtitles.SequenceEqual(Subtitles)) Subtitles = subtitles;
            if (!sounds.SequenceEqual(AudioTracks)) AudioTracks = sounds;
            AudioTrack = sound;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public IReadOnlyList<ChapterMark> Marks { get; private set; } = [];
    public event EventHandler? MarksChanged;

    private void ReadMarks()
    {
        lock (_lock)
        {
            // Not for HLS, and not for a server that cannot be asked for a place.
            if (_disposed || !_started || _input is not { CanSeek: true }) return;
            // Sound, its cover included, has no video track.
            if (Player.VideoTrackCount <= 0) return;
            var marks = ChapterMarks.From(Player.FullChapterDescriptions(-1)
                .Select(c => new ChapterMark(c.TimeOffset / 1000.0, ViewModels.Text.Clean(c.Name).Trim())), Player.Length / 1000.0);
            if (marks.SequenceEqual(Marks)) return;
            Marks = marks;
        }
        MarksChanged?.Invoke(this, EventArgs.Empty);
    }

    public string StreamTitle { get; private set; } = "";
    public bool SoundOnly { get; private set; }
    public event EventHandler? StreamTitleChanged;

    // The position has moved: a new song may have been reached.
    private void ReadTitle()
    {
        lock (_lock)
        {
            if (_disposed || _input is null) return;
            var title = _input.TitleAt(Position.TotalSeconds);
            if (title == StreamTitle) return;
            StreamTitle = title;
        }
        StreamTitleChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool Analyse
    {
        set
        {
            lock (_lock)
            {
                if (_disposed || _analyse == value) return;
                _analyse = value;
                if (!value) DropSound();
                else if (_input is { CanSeek: false } && !_started) CopySound(0);
                (_soundTried, _soundFailed) = (0, 0);
            }
        }
    }

    public bool TryLevels(Span<float> levels)
    {
        // LibVLC tells the time a few times a second only.
        var now = Volatile.Read(ref _time) / 1000.0
            + (_running ? Math.Min(.5, Stopwatch.GetElapsedTime(Volatile.Read(ref _told)).TotalSeconds) : 0);
        var sound = _sound;
        if (sound?.TryAt(now, levels) == true)
        {
            _soundFailed = 0;
            return true;
        }
        // Nothing for this place: started anew after a jump, or not started yet. Not all the time.
        // What cannot be analysed is not tried for ever: each try is a connection and a player of its own.
        if (_running && _soundFailed < 3 && Stopwatch.GetElapsedTime(Volatile.Read(ref _soundTried)).TotalSeconds > 3)
            StartSound(now);
        return false;
    }

    // Off the caller's thread: it waits for the server, and for LibVLC.
    private void StartSound(double now)
    {
        Uri uri;
        CancellationToken film;
        lock (_lock)
        {
            // HLS has no input of its own to read beside.
            if (_disposed || !_analyse || _soundStarting || !_started || _input is null || _uri is null) return;
            _soundTried = Stopwatch.GetTimestamp();
            _soundFailed++;
            if (!_input.CanSeek)
            {
                // Switched on while the station plays. shortcut: where the copy begins is not known, so the newest
                // levels are shown, as near as the two players run; exact from the next station on.
                if (_sound is null) CopySound(double.NaN);
                return;
            }
            (uri, film) = (_uri, _film.Token);
            _soundStarting = true;
        }
        _ = Task.Run(async () =>
        {
            HttpInput? own = null;
            try
            {
                own = await HttpInput.OpenAsync(uri, film).ConfigureAwait(false);
                lock (_lock)
                {
                    if (_disposed || !_analyse || film.IsCancellationRequested) return;
                    DropSound();
                    // A little ahead: its own start takes a moment.
                    var from = Position.TotalSeconds;
                    _sound = new(_vlc, own, own.Demux, from < 1 ? 0 : from + .5);
                    own = null;
                }
            }
            catch (Exception e) when (e is IOException or OperationCanceledException)
            {
                if (e is IOException) UpnpDiagnostics.Report(e);
            }
            finally
            {
                own?.Dispose();
                lock (_lock) _soundStarting = false;
            }
        });
    }

    // While holding _lock. A stream cannot be asked for twice: what arrives is copied, once.
    private void CopySound(double from)
    {
        var middle = double.IsNaN(from) ? _input!.MiddleDemux : null;
        var copy = new CopiedInput(middle);
        _input!.Copy = copy;
        _sound = new(_vlc, copy, middle ?? _input.Demux, from);
    }

    // While holding _lock.
    private void DropSound()
    {
        if (_input is not null) _input.Copy = null;
        _sound?.Dispose();
        _sound = null;
    }

    public async Task<Frame?> PictureAsync(double second, CancellationToken ct)
    {
        // A film that waits for its own bytes is not asked to share the line.
        while (_buffering) await Task.Delay(200, ct).ConfigureAwait(false);
        await _taking.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Uri uri;
            CancellationToken film;
            uint width = 0, height = 0;
            lock (_lock)
            {
                if (_disposed || _uri is null || Marks.Count == 0) return null;
                (uri, film) = (_uri, _film.Token);
                Player.Size(0, ref width, ref height);
                second = Math.Clamp(second, 0, Math.Max(0, Player.Length / 1000.0 - 1));
            }
            using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, film);
            if (_picturesOf != film) DropPictures();
            try
            {
                _pictures ??= await ChapterPictures.OpenAsync(_vlc, uri, width, height, both.Token)
                    .ConfigureAwait(false);
                _picturesOf = film;
                return await _pictures.TakeAsync(TimeSpan.FromSeconds(second), both.Token).ConfigureAwait(false);
            }
            catch (IOException e)
            {
                UpnpDiagnostics.Report(e);
                return null;
            }
            finally
            {
                // A cancelled one has given up its connection.
                if (both.IsCancellationRequested) DropPictures();
            }
        }
        finally
        {
            _taking.Release();
        }
    }

    // While holding _taking.
    private void DropPictures()
    {
        _pictures?.Dispose();
        _pictures = null;
    }

    private async Task DropPicturesAsync()
    {
        await _taking.WaitAsync().ConfigureAwait(false);
        try
        {
            DropPictures();
        }
        finally
        {
            _taking.Release();
        }
    }

    public async Task LoadAsync(Uri uri, DidlItem? metadata, CancellationToken ct)
    {
        if (!(uri.IsAbsoluteUri && uri.Scheme is "http" or "https"))
            throw new IOException("Only http and https can be played.");
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            End();
        }
        if (IsHls(uri, metadata))
        {
            await LoadHlsAsync(uri, ct).ConfigureAwait(false);
            return;
        }
        var input = await HttpInput.OpenAsync(uri, ct).ConfigureAwait(false);
        var film = metadata?.UpnpClass.StartsWith("object.item.videoItem", StringComparison.Ordinal) == true;
        lock (_lock)
        {
            if (_disposed || ct.IsCancellationRequested)
            {
                input.Dispose();
                ct.ThrowIfCancellationRequested();
                throw new ObjectDisposedException(nameof(LibVlcPlaybackBackend));
            }
            End();
            _input = input;
            _uri = uri;
            SoundOnly = !film && (input.ContentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)
                || input.ContentType.Equals("application/ogg", StringComparison.OrdinalIgnoreCase));
            _media = new(_vlc, input);
            if (input.Demux is { } demux) _media.AddOption(":demux=" + demux);
            // A radio server sends half a minute at once, which LibVLC takes for late and drops.
            if (!film && !input.CanSeek) _media.AddOption(":clock-synchro=0");
            // Before a stream is read: the copy then begins where the player does.
            if (_analyse && !film && !input.CanSeek) CopySound(0);
        }
    }

    private static bool IsHls(Uri uri, DidlItem? metadata) =>
        uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)
        || metadata?.Resources.Any(r => r.Uri == uri
            && r.ProtocolInfo.ContentFormat.EndsWith("mpegurl", StringComparison.OrdinalIgnoreCase)) == true;

    private async Task LoadHlsAsync(Uri uri, CancellationToken ct)
    {
        var relay = await HlsRelay.OpenAsync(uri, ct).ConfigureAwait(false);
        lock (_lock)
        {
            if (_disposed || ct.IsCancellationRequested)
            {
                _ = relay.DisposeAsync().AsTask();
                ct.ThrowIfCancellationRequested();
                throw new ObjectDisposedException(nameof(LibVlcPlaybackBackend));
            }
            End();
            _relay = relay;
            _media = new(_vlc, relay.Address);
            // By the content alone LibVLC could also take it for a list of other things.
            _media.AddOption(":demux=adaptive");
        }
    }

    public async Task PlayAsync(CancellationToken ct)
    {
        TaskCompletionSource starting;
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var media = _media ?? throw new InvalidOperationException("Nothing is loaded.");
            // Right after a pause LibVLC may still say that it plays: only what is over starts anew.
            if (_started && Player.State is not (VLCState.Ended or VLCState.Stopped or VLCState.Error))
            {
                Player.SetPause(false);
                _sound?.Pause(false);
                return;
            }
            // After its end the player has to be stopped before it plays again.
            if (_started) Player.Stop();
            starting = _starting = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _started = true;
            if (!Player.Play(media)) throw new IOException("The media cannot be played.");
        }
        await starting.Task.WaitAsync(ct).ConfigureAwait(false);
    }

    public Task PauseAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            if (!_disposed) Player.SetPause(true);
            if (!_disposed) _sound?.Pause(true);
        }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            if (!_disposed) End();
        }
        return Task.CompletedTask;
    }

    public Task SeekAsync(TimeSpan position, CancellationToken ct)
    {
        lock (_lock)
        {
            if (_disposed) return Task.CompletedTask;
            Volatile.Write(ref _time, (long)position.TotalMilliseconds);
            if (_started) Player.Time = (long)position.TotalMilliseconds;
            else _media?.AddOption(FormattableString.Invariant($":start-time={position.TotalSeconds:0.###}"));
        }
        return Task.CompletedTask;
    }

    public Task SetVolumeAsync(int percent, CancellationToken ct)
    {
        lock (_lock)
        {
            Volume = Math.Clamp(percent, 0, 100);
            Apply();
        }
        VolumeChanged?.Invoke(this, new(Volume, Mute));
        return Task.CompletedTask;
    }

    public Task SetMuteAsync(bool mute, CancellationToken ct)
    {
        lock (_lock)
        {
            Mute = mute;
            Apply();
        }
        VolumeChanged?.Invoke(this, new(Volume, Mute));
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        lock (_lock)
        {
            if (_disposed) return;
            End();
            _disposed = true;
        }
        // The second player has to be gone before LibVLC is.
        await DropPicturesAsync().ConfigureAwait(false);
        Player.Dispose();
        _vlc.Dispose();
    }

    /// <summary>What LibVLC is given for a volume of <paramref name="percent"/>.</summary>
    public static int VlcVolume(int percent)
    {
        // Loudness as heard: gain = 10^(10 · log2(p) / 20), half the volume sounds half as loud.
        var gain = Math.Pow(10, 10 * Math.Log2(percent / 100.0) / 20);
        // LibVLC's outputs amplify by the cube of their volume.
        return (int)Math.Round(100 * Math.Cbrt(gain));
    }

    // Under the lock. LibVLC forgets volume and mute when it opens a new output, so they are set again once it plays.
    private void Apply()
    {
        if (_disposed || !_started) return;
        Player.Volume = VlcVolume(Volume);
        Player.Mute = Mute;
    }

    // Under the lock. The order matters: Stop waits for LibVLC's reader, which may be waiting for the server.
    private void End()
    {
        DropSound();
        (_soundTried, _soundFailed) = (0, 0);
        SoundOnly = false;
        if (StreamTitle.Length > 0)
        {
            StreamTitle = "";
            ThreadPool.QueueUserWorkItem(_ => StreamTitleChanged?.Invoke(this, EventArgs.Empty));
        }
        _starting?.TrySetCanceled();
        _starting = null;
        _input?.Cancel();
        if (_started) Player.Stop();
        // Only now: what LibVLC still said while stopping belongs to the old media.
        _session++;
        _started = false;
        _media?.Dispose();
        _media = null;
        _subtitle = _audio = AudioTrack = -1;
        if (Subtitles.Count > 0 || AudioTracks.Count > 0)
        {
            Subtitles = AudioTracks = [];
            // Not from under the lock.
            ThreadPool.QueueUserWorkItem(_ => Changed?.Invoke(this, EventArgs.Empty));
        }
        _input?.Dispose();
        _input = null;
        _uri = null;
        _film.Cancel();
        _film = new();
        _buffering = false;
        _ = DropPicturesAsync();
        if (Marks.Count > 0)
        {
            Marks = [];
            ThreadPool.QueueUserWorkItem(_ => MarksChanged?.Invoke(this, EventArgs.Empty));
        }
        // Only after LibVLC has stopped asking it.
        _ = _relay?.DisposeAsync().AsTask();
        _relay = null;
        Volatile.Write(ref _time, 0);
        Volatile.Write(ref _length, 0);
    }

    // News from a session that is over is dropped.
    private void Later(Action action)
    {
        var session = _session;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                lock (_lock)
                {
                    if (_disposed || session != _session) return;
                }
                action();
            }
            catch (Exception e)
            {
                UpnpDiagnostics.Report(e);
            }
        });
    }

    private static IntPtr Resolve(string library, Assembly assembly, DllImportSearchPath? path) =>
        library is "libvlc" && NativeLibrary.TryLoad("libvlc.so.5", assembly, path, out var handle)
            ? handle
            : IntPtr.Zero;
}
