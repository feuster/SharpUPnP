using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Upnp.Controller;
using Upnp.Core;
using Text = Upnp.App.MediaPlayer.ViewModels.Text;

namespace Upnp.App.Controller.Gui;

/// <summary>A folder or a file of the server.</summary>
public sealed record Entry(DidlObject Object)
{
    public string Title => Text.Clean(Object.Title) is var title && !string.IsNullOrWhiteSpace(title)
        ? title : L.T("(no title)");

    public string Kind => Object is DidlContainer ? "folder" : Object.UpnpClass switch
    {
        { } c when c.StartsWith("object.item.audioItem", StringComparison.Ordinal) => "audio",
        { } c when c.StartsWith("object.item.videoItem", StringComparison.Ordinal) => "video",
        { } c when c.StartsWith("object.item.imageItem", StringComparison.Ordinal) => "image",
        _ => "file",
    };

    /// <summary>The kind as a screen reader says it.</summary>
    public string KindName => Kind switch
    {
        "folder" => L.T("folder"),
        "audio" => L.T("audio"),
        "video" => L.T("video"),
        "image" => L.T("image"),
        _ => L.T("file"),
    };

    public bool IsFolder => Kind == "folder";
    public bool IsAudio => Kind == "audio";
    public bool IsVideo => Kind == "video";
    public bool IsImage => Kind == "image";
    public bool IsFile => Kind == "file";
}

/// <summary>A control point: what a server holds, and what a renderer does.</summary>
/// <remarks>The renderer is asked about once a second; no events are subscribed to.</remarks>
public sealed class ControllerViewModel : ObservableObject
{
    // How near the end a title was last seen playing, for the renderer's stop to count as its end.
    private static readonly TimeSpan EndMargin = TimeSpan.FromSeconds(3);
    private readonly Func<CancellationToken, Task<Devices>> _find;
    private readonly Stack<(string Id, string Title)> _path = new();
    private IReadOnlyList<Server> _servers = [];
    private IReadOnlyList<Renderer> _renderers = [];
    private Server? _server;
    private Renderer? _renderer;
    private Browse? _browse;
    private CancellationTokenSource _listing = new();
    private IReadOnlyList<Entry> _entries = [];
    private bool _isBusy, _isPlaying, _isMuted, _seeking, _sought, _sending;
    // The question to the renderer that is under way.
    private CancellationTokenSource? _poll;
    private double _position, _duration;
    private int _volume;
    private string _message = "", _state = "", _title = "";
    private string? _uri;
    // What was played, and the list it came from: the next of it follows.
    private IReadOnlyList<Entry> _queue = [];
    private Entry? _current;
    private bool _ending;
    private string _searchText = "";

    public ControllerViewModel(Func<CancellationToken, Task<Devices>> find)
    {
        _find = find;
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        // Each may be used while another still waits for its server.
        OpenCommand = new AsyncRelayCommand<Entry>(OpenAsync, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        BackCommand = new AsyncRelayCommand(BackAsync, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        PlayPauseCommand = new AsyncRelayCommand(() => SendAsync((r, ct) =>
            IsPlaying ? r.Transport.PauseAsync(ct) : r.Transport.PlayAsync(ct)));
        StopCommand = new AsyncRelayCommand(() =>
        {
            // Stopped here: nothing follows.
            _current = null;
            return SendAsync((r, ct) => r.Transport.StopAsync(ct));
        });
        SearchCommand = new AsyncRelayCommand(SearchAsync, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        MuteCommand = new AsyncRelayCommand(() => SendAsync((r, ct) =>
            r.Rendering?.SetMuteAsync(!IsMuted, ct) ?? Task.CompletedTask));
    }

    public IAsyncRelayCommand RefreshCommand { get; }
    public IAsyncRelayCommand<Entry> OpenCommand { get; }
    public IAsyncRelayCommand BackCommand { get; }
    public IAsyncRelayCommand PlayPauseCommand { get; }
    public IAsyncRelayCommand StopCommand { get; }
    public IAsyncRelayCommand MuteCommand { get; }
    public IAsyncRelayCommand SearchCommand { get; }
    public string SearchText { get => _searchText; set => SetProperty(ref _searchText, value); }

    /// <summary>How long a device may take to answer.</summary>
    public TimeSpan Limit { get; init; } = TimeSpan.FromSeconds(30);

    public IReadOnlyList<Server> Servers { get => _servers; private set => SetProperty(ref _servers, value); }
    public IReadOnlyList<Renderer> Renderers { get => _renderers; private set => SetProperty(ref _renderers, value); }
    public IReadOnlyList<Entry> Entries { get => _entries; private set => SetProperty(ref _entries, value); }
    public bool IsBusy { get => _isBusy; private set => SetProperty(ref _isBusy, value); }
    public string Message { get => _message; private set => SetProperty(ref _message, value); }
    public string Title { get => _title; private set => SetProperty(ref _title, value); }
    public string State { get => _state; private set => SetProperty(ref _state, value); }
    public bool CanGoBack => _path.Count > 0;
    public string Path => string.Join(" / ", _path.Reverse().Select(p => p.Title));

    /// <summary>The folder that was left by going up: the list stands on it again.</summary>
    public string? CameFrom { get; private set; }

    public Server? Server
    {
        get => _server;
        set
        {
            if (!SetProperty(ref _server, value)) return;
            _path.Clear();
            CameFrom = null;
            SearchText = "";
            Moved();
            _ = ConnectAsync();
        }
    }

    public Renderer? Renderer
    {
        get => _renderer;
        set
        {
            var before = _renderer;
            if (!SetProperty(ref _renderer, value)) return;
            Forget();
            OnPropertyChanged(nameof(CanControl));
            OnPropertyChanged(nameof(HasVolume));
            // The server's links must be those of this renderer's network.
            if (before is not null) _ = ConnectAsync();
            _ = PollAsync();
        }
    }

    public bool CanControl => _renderer is not null;
    public bool HasVolume => _renderer?.Rendering is not null;
    public bool IsPlaying
    {
        get => _isPlaying;
        private set
        {
            if (SetProperty(ref _isPlaying, value)) OnPropertyChanged(nameof(PlayLabel));
        }
    }

    public string PlayLabel => IsPlaying ? L.T("Pause") : L.T("Play");
    public bool IsMuted { get => _isMuted; private set => SetProperty(ref _isMuted, value); }
    public double Position { get => _position; set => SetPosition(value); }
    public double Duration => _duration;
    public double SeekMaximum => _duration > 0 ? _duration : 1;
    public bool CanSeek => _duration > 0 && CanControl;
    public string Time => $"{Clock(_position)} / {(_duration > 0 ? Clock(_duration) : "--:--")}";

    public int Volume
    {
        get => _volume;
        set
        {
            if (!SetProperty(ref _volume, value)) return;
            _ = SendVolumeAsync();
        }
    }

    public void BeginSeek() => _seeking = true;

    public async Task EndSeekAsync()
    {
        // Releasing the slider ends the drag too: only the first of the two seeks.
        if (!_seeking) return;
        _seeking = false;
        var to = TimeSpan.FromSeconds(_position);
        _sought = true;
        try
        {
            await SendAsync((r, ct) => r.Transport.SeekAsync(to, ct));
        }
        finally
        {
            _sought = false;
        }
        await PollAsync();
    }

    /// <summary>Asks the renderer what it does.</summary>
    public async Task PollAsync()
    {
        if (_renderer is not { } renderer || _poll is not null) return;
        using var limit = new CancellationTokenSource(Limit);
        _poll = limit;
        Entry? next = null;
        try
        {
            var state = await renderer.Transport.GetStateAsync(limit.Token);
            var at = await renderer.Transport.GetPositionAsync(limit.Token);
            var volume = renderer.Rendering is null ? null : await renderer.Rendering.GetVolumeAsync(limit.Token);
            var mute = renderer.Rendering is null ? null : await renderer.Rendering.GetMuteAsync(limit.Token);
            if (renderer != _renderer) return;
            IsPlaying = state is "PLAYING" or "TRANSITIONING";
            State = state switch
            {
                "PAUSED_PLAYBACK" => L.T("paused"),
                "NO_MEDIA_PRESENT" => L.T("nothing loaded"),
                "PLAYING" => L.T("playing"),
                "STOPPED" => L.T("stopped"),
                "TRANSITIONING" => L.T("loading"),
                _ => Text.Clean(state).Replace('_', ' ').ToLowerInvariant(),
            };
            // Someone else started something else: the title is not its name.
            if (_uri is not null && at.Uri is { Length: > 0 } now && now != _uri) (_uri, Title) = (null, "");
            // A renderer says only that it stopped: at the end of the title, if that is where it last was.
            if (state is "STOPPED" or "NO_MEDIA_PRESENT")
            {
                if (_ending && _uri is not null) next = Next();
                _ending = false;
            }
            else if (state != "TRANSITIONING")
            {
                _ending = state == "PLAYING" && at is { Duration: { } length, Position: { } reached }
                    && length > TimeSpan.Zero && length - reached <= EndMargin;
            }
            SetDuration(at.Duration?.TotalSeconds ?? 0);
            if (!_seeking && !_sought && at.Position is { } position) SetPosition(position.TotalSeconds);
            if (volume is { } percent && !_sending) SetProperty(ref _volume, percent, nameof(Volume));
            if (mute is { } muted) IsMuted = muted;
        }
        catch (Exception e)
        {
            if (renderer == _renderer) State = Why(e);
        }
        finally
        {
            if (_poll == limit) _poll = null;
        }
        if (next is not null) await PlayAsync(next);
    }

    private Entry? Next() => _current is null ? null
        : _queue.SkipWhile(e => e != _current).Skip(1).FirstOrDefault(e => e.Object is DidlItem);

    private Task SearchAsync()
    {
        var term = SearchText.Trim();
        if (term.Length == 0 || _browse is null) return Task.CompletedTask;
        // A new search takes the place of the one shown.
        if (_path.TryPeek(out var top) && top.Id.StartsWith(Network.SearchPrefix, StringComparison.Ordinal)) _path.Pop();
        _path.Push((Network.SearchPrefix + term, $"{L.T("Search results")}: {term}"));
        CameFrom = null;
        Moved();
        return ListAsync();
    }

    private async Task RefreshAsync()
    {
        Message = "";
        IsBusy = true;
        try
        {
            using var limit = new CancellationTokenSource(Limit);
            var found = await _find(limit.Token);
            // Chosen again by name: a device that is still there stays chosen.
            var (server, renderer) = (Server?.Name, Renderer?.Name);
            Servers = found.Servers;
            Renderers = found.Renderers;
            // Never one of several by itself: it would play in a room nobody chose.
            Renderer = found.Renderers.FirstOrDefault(r => r.Name == renderer)
                ?? (found.Renderers.Count == 1 ? found.Renderers[0] : null);
            Server = found.Servers.FirstOrDefault(s => s.Name == server) ?? found.Servers.FirstOrDefault();
            IsBusy = false;
            if (found.Servers.Count == 0 || found.Renderers.Count == 0)
                Message = L.F("Found {0} servers and {1} renderers.", found.Servers.Count, found.Renderers.Count);
        }
        catch (Exception e)
        {
            IsBusy = false;
            Message = Why(e);
        }
    }

    private async Task ConnectAsync()
    {
        _browse = null;
        var server = _server;
        if (server is null)
        {
            Entries = [];
            return;
        }
        try
        {
            using var limit = new CancellationTokenSource(Limit);
            var browse = await server.Open(_renderer, limit.Token);
            if (server != _server) return;
            _browse = browse;
            await ListAsync();
        }
        catch (Exception e)
        {
            if (server == _server) Message = Why(e);
        }
    }

    private async Task ListAsync()
    {
        if (_browse is not { } browse) return;
        var before = _listing;
        var listing = _listing = new();
        var entries = new ObservableCollection<Entry>();
        Entries = entries;
        IsBusy = true;
        Message = "";
        try
        {
            await before.CancelAsync();
            if (listing != _listing) return;
            listing.CancelAfter(TimeSpan.FromMinutes(2));
            await foreach (var page in browse(_path.TryPeek(out var folder) ? folder.Id : "0", listing.Token))
            {
                if (listing != _listing) return;
                foreach (var o in page) entries.Add(new(o));
            }
            if (listing == _listing && entries.Count == 0)
                Message = _path.TryPeek(out var shown) && shown.Id.StartsWith(Network.SearchPrefix, StringComparison.Ordinal)
                    ? L.T("No title contains this.") : L.T("This folder is empty.");
        }
        catch (Exception e)
        {
            if (listing == _listing) Message = Why(e);
        }
        finally
        {
            if (listing == _listing) IsBusy = false;
        }
    }

    private Task OpenAsync(Entry? entry)
    {
        if (entry is null) return Task.CompletedTask;
        if (entry.Object is not DidlItem item) 
        {
            _path.Push((entry.Object.Id, entry.Title));
            CameFrom = null;
            Moved();
            return ListAsync();
        }
        _queue = [.. Entries];
        return PlayAsync(entry);
    }

    private Task BackAsync()
    {
        if (!_path.TryPop(out var left)) return Task.CompletedTask;
        CameFrom = left.Id;
        Moved();
        return ListAsync();
    }

    private async Task PlayAsync(Entry entry)
    {
        var item = (DidlItem)entry.Object;
        _current = null;
        _ending = false;
        Message = "";
        if (_renderer is null)
        {
            Message = L.T("Choose a renderer first.");
            return;
        }
        if (item.Resources.FirstOrDefault(r => r.ProtocolInfo.Protocol == "http-get" && AVTransportClient.IsWeb(r.Uri))
            is not { } media)
        {
            Message = L.T("There is nothing to play here.");
            return;
        }
        await SendAsync(async (r, ct) =>
        {
            await r.Transport.SetUriAsync(media.Uri, item, ct);
            (_uri, Title, _current) = (media.Uri.AbsoluteUri, entry.Title, entry);
            await r.Transport.PlayAsync(ct);
        });
    }

    // One command to the chosen renderer, then what it did with it.
    private async Task SendAsync(Func<Renderer, CancellationToken, Task> command)
    {
        if (_renderer is not { } renderer) return;
        Message = "";
        try
        {
            using var limit = new CancellationTokenSource(Limit);
            await command(renderer, limit.Token);
        }
        catch (Exception e)
        {
            Message = Why(e);
        }
        await PollAsync();
    }

    // The slider moves faster than a renderer answers: only the latest value follows.
    private async Task SendVolumeAsync()
    {
        if (_sending || _renderer?.Rendering is not { } rendering) return;
        _sending = true;
        try
        {
            int sent;
            do
            {
                using var limit = new CancellationTokenSource(Limit);
                await rendering.SetVolumeAsync(sent = _volume, limit.Token);
            }
            while (sent != _volume && rendering == _renderer?.Rendering);
        }
        catch (Exception e)
        {
            Message = Why(e);
        }
        finally
        {
            _sending = false;
        }
    }

    private void Forget()
    {
        // A renderer that hangs must not hold up the questions to the next.
        _poll?.Cancel();
        _poll = null;
        _seeking = false;
        _uri = null;
        _current = null;
        _ending = false;
        Title = State = Message = "";
        IsPlaying = IsMuted = false;
        SetDuration(0);
        SetPosition(0);
        SetProperty(ref _volume, 0, nameof(Volume));
    }

    private void SetPosition(double seconds)
    {
        if (SetProperty(ref _position, seconds, nameof(Position))) OnPropertyChanged(nameof(Time));
    }

    private void SetDuration(double seconds)
    {
        _duration = seconds;
        OnPropertyChanged(nameof(Duration));
        OnPropertyChanged(nameof(SeekMaximum));
        OnPropertyChanged(nameof(CanSeek));
        OnPropertyChanged(nameof(Time));
    }

    private void Moved()
    {
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(Path));
    }

    private static string Clock(double seconds) => TimeSpan.FromSeconds(seconds) is var t && t.TotalHours >= 1
        ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    // Whatever a device does: it ends as a line in the window.
    private static string Why(Exception e)
    {
        UpnpDiagnostics.Report(e);
        var why = e is OperationCanceledException ? L.T("The device takes too long.")
            : Text.Clean(e.Message.Length > 200 ? e.Message[..200] : e.Message);
        return why.Length > 0 ? why : L.T("The device could not be reached.");
    }
}
