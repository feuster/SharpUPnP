using Upnp.Core;

namespace Upnp.Client.Tests;

/// <summary>Records calls; loading can be held back or fail.</summary>
internal sealed class FakeBackend : IMediaPlaybackBackend
{
    public List<string> Calls { get; } = [];
    public TaskCompletionSource? HoldLoad { get; set; }
    public TaskCompletionSource? HoldPlay { get; set; }
    public TaskCompletionSource? HoldVolume { get; set; }
    public TaskCompletionSource? HoldPause { get; set; }
    public bool IgnoreCancel { get; set; }
    /// <summary>A cancelled load takes a moment to end and then reports a failure.</summary>
    public bool SlowUnwind { get; set; }
    public ManualResetEventSlim? BlockLoad { get; set; }
    public Action? OnCancel { get; set; }
    public bool Overlapped { get; private set; }
    private volatile bool _loading;
    public bool Fail { get; set; }
    public TimeSpan Position { get; set; }
    public TimeSpan? Duration { get; set; }
    public int Volume { get; set; } = 100;
    public bool Mute { get; set; }
    public IReadOnlyList<ProtocolInfo> SupportedProtocols { get; } = [new("http-get", "*", "audio/mpeg", "*")];

    public event EventHandler<PlaybackStateChangedEventArgs>? StateChanged;
    public event EventHandler<PositionChangedEventArgs>? PositionChanged;
    public event EventHandler<MetadataChangedEventArgs>? MetadataChanged;
    public event EventHandler<VolumeChangedEventArgs>? VolumeChanged;

    public void RaisePosition() => PositionChanged?.Invoke(this, new(Position));
    public void RaiseMetadata(DidlItem item) => MetadataChanged?.Invoke(this, new(item));
    public void RaiseVolume() => VolumeChanged?.Invoke(this, new(Volume, Mute));

    public void Raise(PlaybackState state) => StateChanged?.Invoke(this, new(state));

    private Task Call(string call)
    {
        Overlapped |= _loading;
        lock (Calls) Calls.Add(call);
        return Fail ? Task.FromException(new IOException("broken")) : Task.CompletedTask;
    }

    public async Task LoadAsync(Uri uri, DidlItem? metadata, CancellationToken ct)
    {
        await Call($"load {uri.AbsolutePath}");
        _loading = true;
        try
        {
            if (OnCancel is { } action) ct.Register(action);
            BlockLoad?.Wait(CancellationToken.None);
            if (HoldLoad is { } hold) await (IgnoreCancel ? hold.Task : hold.Task.WaitAsync(ct));
        }
        catch (OperationCanceledException) when (SlowUnwind)
        {
            await Task.Delay(100, CancellationToken.None);
            Raise(PlaybackState.Failed);
            throw new IOException("aborted");
        }
        finally
        {
            _loading = false;
        }
    }

    public async Task PlayAsync(CancellationToken ct)
    {
        await Call("play");
        if (HoldPlay is { } hold) await hold.Task.WaitAsync(ct);
    }

    public async Task PauseAsync(CancellationToken ct)
    {
        await Call("pause");
        if (HoldPause is { } hold) await hold.Task.WaitAsync(ct);
    }
    public Task StopAsync(CancellationToken ct) => Call("stop");
    public Task SeekAsync(TimeSpan position, CancellationToken ct) => Call($"seek {position.TotalSeconds}");
    public async Task SetVolumeAsync(int percent, CancellationToken ct)
    {
        await Call($"volume {percent}");
        if (HoldVolume is { } hold) await hold.Task.WaitAsync(ct);
    }
    public Task SetMuteAsync(bool mute, CancellationToken ct) => Call($"mute {mute}");
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
