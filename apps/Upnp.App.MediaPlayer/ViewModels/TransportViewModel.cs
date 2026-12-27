using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Upnp.App.MediaPlayer.Services;
using Upnp.Client;
using Upnp.Core;

namespace Upnp.App.MediaPlayer.ViewModels;

/// <summary>The transport bar. Everything goes through the control, so controllers hear of it.</summary>
public sealed class TransportViewModel : ObservableObject, IDisposable
{
    private const string Failed = "This media cannot be played.";
    private readonly IMediaRendererControl _control;
    private readonly Action<Action> _post;
    private bool _hasMedia, _isPlaying, _isMuted, _seeking, _sending;
    private double _position, _duration;
    private int _volume;
    private string _message = "";
    private readonly TimeProvider _time;
    private bool _sliding;
    // Since when the picture of a slideshow is seen.
    private long _shownAt;
    private Uri? _shown;

    private readonly ITracks? _tracks;
    private bool _filling;

    public TransportViewModel(IMediaRendererControl control, Action<Action> post, ITracks? tracks = null,
        TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _control = control;
        _post = post;
        _tracks = tracks;
        if (tracks is not null) tracks.Changed += (_, _) => _post(() =>
        {
            // A list that gets new entries sets a choice of its own.
            _filling = true;
            OnPropertyChanged(nameof(Subtitles));
            OnPropertyChanged(nameof(HasSubtitles));
            OnPropertyChanged(nameof(AudioTracks));
            OnPropertyChanged(nameof(HasAudioTracks));
            _filling = false;
            OnPropertyChanged(nameof(Subtitle));
            OnPropertyChanged(nameof(AudioTrack));
        });
        PlayPauseCommand = new AsyncRelayCommand(() =>
            RunAsync(IsPlaying ? _control.PauseAsync : _control.PlayAsync));
        StopCommand = new AsyncRelayCommand(() =>
        {
            IsSliding = false;
            return RunAsync(_control.StopAsync);
        });
        SlideshowCommand = new AsyncRelayCommand(ToggleSlideshowAsync);
        MuteCommand = new AsyncRelayCommand(() => RunAsync(ct => _control.SetMuteAsync(!_control.State.Mute, ct)));
        PreviousCommand = new AsyncRelayCommand(() => RunAsync(ct => _control.SkipAsync(-1, ct)),
            // Another press overtakes a track that is still loading.
            () => _control.State.HasPrevious, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        NextCommand = new AsyncRelayCommand(() => RunAsync(ct => _control.SkipAsync(1, ct)),
            () => _control.State.HasNext, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        RepeatCommand = new AsyncRelayCommand(() => RunAsync(ct =>
            _control.SetRepeatAsync(NextRepeat(), ct)));
        control.StateChanged += OnState;
        Apply();
    }

    public IReadOnlyList<TrackChoice> Subtitles => _tracks?.Subtitles ?? [];
    public bool HasSubtitles => Subtitles.Count > 0;

    public TrackChoice? Subtitle
    {
        get => Subtitles.FirstOrDefault(c => c.Id == _tracks!.Subtitle);
        set
        {
            if (value is null || _filling) return;
            _tracks?.SelectSubtitle(value.Id);
            // There is more than one bar showing it.
            OnPropertyChanged(nameof(Subtitle));
        }
    }

    public IReadOnlyList<TrackChoice> AudioTracks => _tracks?.AudioTracks ?? [];
    public bool HasAudioTracks => AudioTracks.Count > 0;

    public TrackChoice? AudioTrack
    {
        get => AudioTracks.FirstOrDefault(c => c.Id == _tracks!.AudioTrack);
        set
        {
            if (value is null || _filling) return;
            _tracks?.SelectAudioTrack(value.Id);
            // There is more than one bar showing it.
            OnPropertyChanged(nameof(AudioTrack));
        }
    }

    public IAsyncRelayCommand PlayPauseCommand { get; }
    public IAsyncRelayCommand StopCommand { get; }
    public IAsyncRelayCommand MuteCommand { get; }
    public IAsyncRelayCommand PreviousCommand { get; }
    public IAsyncRelayCommand NextCommand { get; }
    /// <summary>Goes through off, one and all.</summary>
    public IAsyncRelayCommand RepeatCommand { get; }
    /// <summary>Starts or ends going through the pictures of the queue by itself.</summary>
    public IAsyncRelayCommand SlideshowCommand { get; }

    private bool IsPicture =>
        _control.State.Metadata?.UpnpClass.StartsWith("object.item.imageItem", StringComparison.Ordinal) == true;

    public bool CanSlide => IsPicture && _control.State.Tracks > 1;

    /// <summary>A picture by itself is not repeated, only a slideshow is.</summary>
    public bool ShowsRepeat => !IsPicture || IsSliding;

    public bool IsSliding
    {
        get => _sliding;
        private set
        {
            if (!SetProperty(ref _sliding, value)) return;
            _shownAt = _time.GetTimestamp();
            OnPropertyChanged(nameof(ShowsRepeat));
        }
    }

    // Repeating one picture would hold a slideshow: for pictures there are only off and all.
    private RepeatMode NextRepeat() => IsPicture
        ? _control.State.Repeat == RepeatMode.All ? RepeatMode.Off : RepeatMode.All
        : (RepeatMode)(((int)_control.State.Repeat + 1) % 3);

    /// <summary>Starts a slideshow of the queue of pictures that plays; one that runs goes on.</summary>
    public Task StartSlideshowAsync() => IsSliding || !CanSlide ? Task.CompletedTask : ToggleSlideshowAsync();

    private async Task ToggleSlideshowAsync()
    {
        IsSliding = !IsSliding;
        if (!IsSliding) return;
        var state = _control.State;
        // Started on the last one, it begins again at the first.
        if (!state.HasNext) await RunAsync(ct => _control.SkipAsync(1 - state.Track, ct));
        if (_control.State.Transport != TransportState.Playing) await RunAsync(_control.PlayAsync);
    }

    private void Slide()
    {
        if (!IsSliding) return;
        var state = _control.State;
        // Paused or still loading does not count. A broken picture does, or it would hold the slideshow.
        if (state.Transport != TransportState.Playing && !state.Failed) _shownAt = _time.GetTimestamp();
        else if (_time.GetElapsedTime(_shownAt) >= TimeSpan.FromSeconds(Settings.SlideSeconds))
        {
            _shownAt = _time.GetTimestamp();
            if (state.HasNext) _ = RunAsync(ct => _control.SkipAsync(1, ct));
            else IsSliding = false;
        }
    }

    public string RepeatLabel => L.T(_control.State.Repeat switch
    {
        RepeatMode.One when IsPicture => "Repeat: off",
        RepeatMode.One => "Repeat: one",
        RepeatMode.All => "Repeat: all",
        _ => "Repeat: off",
    });

    public bool HasMedia
    {
        get => _hasMedia;
        private set
        {
            if (SetProperty(ref _hasMedia, value)) OnPropertyChanged(nameof(CanSeek));
        }
    }
    public bool IsPlaying
    {
        get => _isPlaying;
        private set
        {
            if (SetProperty(ref _isPlaying, value)) OnPropertyChanged(nameof(PlayLabel));
        }
    }

    public string PlayLabel => L.T(IsPlaying ? "Pause" : "Play");

    /// <summary>Without a length there is nowhere to jump to.</summary>
    public bool CanSeek => HasMedia && Duration > 0;
    public bool IsMuted { get => _isMuted; private set => SetProperty(ref _isMuted, value); }

    /// <summary>Why the last command did not work; empty when it did.</summary>
    public string Message { get => _message; private set => SetProperty(ref _message, L.T(value)); }

    /// <summary>Shows why something the view did has not worked; empty takes it away.</summary>
    public void Report(string message) => Message = message;

    /// <summary>Seconds.</summary>
    public double Position
    {
        get => _position;
        set
        {
            if (SetProperty(ref _position, value)) OnPropertyChanged(nameof(Time));
        }
    }

    /// <summary>Seconds; 0 when unknown.</summary>
    public double Duration
    {
        get => _duration;
        private set
        {
            if (!SetProperty(ref _duration, value)) return;
            OnPropertyChanged(nameof(Time));
            OnPropertyChanged(nameof(CanSeek));
            OnPropertyChanged(nameof(SeekMaximum));
        }
    }

    /// <summary>The end of the seek slider. Without a length a day, which playback does not reach.</summary>
    public double SeekMaximum => Duration > 0 ? Duration : TimeSpan.FromDays(1).TotalSeconds;

    public string Time => $"{Format(Position)} / {(Duration > 0 ? Format(Duration) : "--:--")}";

    public int Volume
    {
        get => _volume;
        set
        {
            if (SetProperty(ref _volume, value)) _ = RunAsync(ct => _control.SetVolumeAsync(value, ct));
        }
    }

    /// <summary>The user took hold of the seek slider.</summary>
    public void BeginSeek() => _seeking = true;

    /// <summary>The user let go of it.</summary>
    public async Task EndSeekAsync()
    {
        // One drag ends twice: the pointer is released and the thumb says its drag is over.
        if (!_seeking || _sending) return;
        _sending = true;
        var target = TimeSpan.FromSeconds(Position);
        try
        {
            await RunAsync(ct => _control.SeekAsync(target, ct));
        }
        finally
        {
            _seeking = _sending = false;
        }
    }

    /// <summary>Called by the view a few times a second.</summary>
    public void Tick()
    {
        if (!_seeking) Position = _control.Position.TotalSeconds;
        Slide();
    }

    public void Dispose() => _control.StateChanged -= OnState;

    private void OnState(object? sender, RendererState state) => _post(Apply);

    private void Apply()
    {
        var state = _control.State;
        HasMedia = state.Uri is not null;
        IsPlaying = state.Transport == TransportState.Playing;
        IsMuted = state.Mute;
        // Not through the property: that would send the value back.
        SetProperty(ref _volume, state.Volume, nameof(Volume));
        Duration = state.Duration?.TotalSeconds ?? 0;
        OnPropertyChanged(nameof(RepeatLabel));
        OnPropertyChanged(nameof(CanSlide));
        OnPropertyChanged(nameof(ShowsRepeat));
        if (!CanSlide) IsSliding = false;
        // Another picture, also one that was skipped to by hand, gets its full time.
        if (_shown != state.Uri) (_shown, _shownAt) = (state.Uri, _time.GetTimestamp());
        PreviousCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
        if (state.Failed && state.Transport == TransportState.Stopped) Message = Failed;
        else if (Message == L.T(Failed)) Message = "";
        if (!_seeking) Position = _control.Position.TotalSeconds;
    }

    private async Task RunAsync(Func<CancellationToken, Task> command)
    {
        try
        {
            await command(CancellationToken.None);
            if (!_control.State.Failed) Message = "";
        }
        catch (UpnpException e)
        {
            Message = e.Message;
        }
        catch (OperationCanceledException)
        {
            // Overtaken by a later command.
        }
    }

    private static string Format(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");
    }
}
