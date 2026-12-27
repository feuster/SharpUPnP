using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Upnp.Client;
using Upnp.Core;

namespace Upnp.App.MediaPlayer.ViewModels;

/// <summary>A media server on the network.</summary>
/// <remarks><c>Browse</c> gives the content of a folder page by page.</remarks>
public sealed record LibraryServer(string Name,
    Func<string, CancellationToken, IAsyncEnumerable<IReadOnlyList<DidlObject>>> Browse, bool Answers = true);

/// <summary>A line of the library: a server, a folder or a file.</summary>
public sealed record LibraryEntry(string Title, bool IsFolder, LibraryServer Server, DidlObject? Object)
{
    public string Label => string.IsNullOrWhiteSpace(Title) ? L.T("(no title)") : Title;

    /// <summary>What it is, as the web page tells it apart: folder, audio, video, image or file.</summary>
    public string Kind => IsFolder ? "folder" : Object?.UpnpClass switch
    {
        { } c when c.StartsWith("object.item.audioItem", StringComparison.Ordinal) => "audio",
        { } c when c.StartsWith("object.item.videoItem", StringComparison.Ordinal) => "video",
        { } c when c.StartsWith("object.item.imageItem", StringComparison.Ordinal) => "image",
        _ => "file",
    };

    /// <summary><see cref="Kind"/> as it is said to the user.</summary>
    public string KindName => L.T(Kind);

    public bool IsAudio => Kind == "audio";
    public bool IsVideo => Kind == "video";
    public bool IsImage => Kind == "image";
    public bool IsFile => Kind == "file";
}

/// <summary>Browses media servers and plays a file, without a controller.</summary>
public sealed class LibraryViewModel : ObservableObject
{
    private readonly Func<CancellationToken, IAsyncEnumerable<LibraryServer>> _find;
    private readonly IMediaRendererControl _control;
    // The folders that lead to what is shown; empty at the list of servers.
    private readonly Stack<LibraryEntry> _path = new();
    // Lists only grow: what is selected stays selected.
    private ObservableCollection<LibraryEntry> _servers = [];
    private IReadOnlyList<LibraryEntry> _entries = [];
    // The search for servers goes on while a folder is read, so each has its own.
    private CancellationTokenSource _listing = new(), _search = new();
    private bool _searching;
    private string _searchMessage = "";
    private bool _isBusy;
    private string _message = "";

    public LibraryViewModel(Func<CancellationToken, IAsyncEnumerable<LibraryServer>> find,
        IMediaRendererControl control)
    {
        _find = find;
        _control = control;
        // Each may be used while another still waits for its server.
        const AsyncRelayCommandOptions any = AsyncRelayCommandOptions.AllowConcurrentExecutions;
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, any);
        OpenCommand = new AsyncRelayCommand<LibraryEntry>(OpenAsync, any);
        BackCommand = new AsyncRelayCommand(BackAsync, any);
    }

    public IAsyncRelayCommand RefreshCommand { get; }
    public IAsyncRelayCommand<LibraryEntry> OpenCommand { get; }
    public IAsyncRelayCommand BackCommand { get; }

    public IReadOnlyList<LibraryEntry> Entries { get => _entries; private set => SetProperty(ref _entries, value); }
    public bool IsBusy { get => _isBusy; private set => SetProperty(ref _isBusy, value); }
    public string Message { get => _message; private set => SetProperty(ref _message, L.T(value)); }
    public bool CanGoBack => _path.Count > 0;

    /// <summary>Where a slideshow of what is listed begins; null with fewer than two pictures.</summary>
    public LibraryEntry? FirstPicture =>
        Entries.Where(e => e.IsImage && Playable(e) is not null).Take(2).ToList() is [var first, _] ? first : null;

    public bool HasPictures => FirstPicture is not null;

    /// <summary>How long a list may take, all its pages together.</summary>
    public TimeSpan Limit { get; init; } = TimeSpan.FromMinutes(2);
    public string Path => string.Join(" / ", _path.Reverse().Select(e => e.Title));

    // Servers may send megabytes, which would freeze the window or push the list out of it.
    private static string Short(string text)
    {
        const int Most = 200;
        return Text.Clean(text.Length > Most ? text[..Most] : text);
    }

    private async Task RefreshAsync()
    {
        _path.Clear();
        Moved();
        // Replaced before anything is awaited: a command that comes meanwhile then replaces these.
        var listing = _listing;
        _listing = new();
        var before = _search;
        var search = _search = new();
        var servers = _servers = [];
        _searching = true;
        _searchMessage = "";
        Show(servers, true, "");
        try
        {
            // What was asked before is of no interest any more.
            await listing.CancelAsync();
            await before.CancelAsync();
            if (search != _search) return;
            search.CancelAfter(Limit);
            await foreach (var server in _find(search.Token))
            {
                if (search != _search) return;
                Insert(servers, new(Short(server.Name), true, server, null));
            }
            if (search == _search && servers.Count == 0) _searchMessage = "No media server found.";
        }
        catch (Exception e)
        {
            if (search != _search) return;
            _searchMessage = Why(e);
        }
        finally
        {
            if (search == _search)
            {
                _searching = false;
                if (Entries == servers) Show(servers, false, _searchMessage);
            }
        }
    }

    // By name, those that do not answer at the end.
    private static void Insert(ObservableCollection<LibraryEntry> servers, LibraryEntry entry)
    {
        var at = servers.TakeWhile(s => s.Server.Answers != entry.Server.Answers
            ? s.Server.Answers
            : string.Compare(s.Title, entry.Title, StringComparison.CurrentCultureIgnoreCase) <= 0).Count();
        servers.Insert(at, entry);
    }

    private Task OpenAsync(LibraryEntry? entry)
    {
        if (entry is null) return Task.CompletedTask;
        if (!entry.IsFolder) return PlayAsync(entry);
        _path.Push(entry);
        Moved();
        return BrowseAsync(entry);
    }

    private Task BackAsync()
    {
        if (!_path.TryPop(out _)) return Task.CompletedTask;
        Moved();
        if (_path.TryPeek(out var folder)) return BrowseAsync(folder);
        // The servers are known already, or still coming in.
        var listing = _listing;
        _listing = new();
        Show(_servers, _searching, _searchMessage);
        return listing.CancelAsync();
    }

    private void Moved()
    {
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(Path));
    }

    private void Show(IReadOnlyList<LibraryEntry> entries, bool busy, string message)
    {
        Entries = entries;
        IsBusy = busy;
        Message = message;
        OnPropertyChanged(nameof(HasPictures));
    }

    private async Task BrowseAsync(LibraryEntry folder)
    {
        var before = _listing;
        var listing = _listing = new();
        var entries = new ObservableCollection<LibraryEntry>();
        Show(entries, true, "");
        try
        {
            await before.CancelAsync();
            if (listing != _listing) return;
            listing.CancelAfter(Limit);
            await foreach (var page in folder.Server.Browse(folder.Object?.Id ?? "0", listing.Token))
            {
                if (listing != _listing) return;
                foreach (var o in page)
                    entries.Add(new(Short(o.Title), o is DidlContainer, folder.Server, o));
                OnPropertyChanged(nameof(HasPictures));
            }
            if (listing == _listing && entries.Count == 0) Message = "This folder is empty.";
        }
        catch (Exception e)
        {
            // What arrived before stays.
            if (listing == _listing) Message = Why(e);
        }
        finally
        {
            if (listing == _listing) IsBusy = false;
        }
    }

    // Whatever a server does: it ends as a line in the window.
    private static string Why(Exception e)
    {
        UpnpDiagnostics.Report(e);
        var why = e is OperationCanceledException ? "The server takes too long." : Short(e.Message);
        return why.Length > 0 ? why : "The server could not be read.";
    }

    private static QueueEntry? Playable(LibraryEntry entry) =>
        entry.Object is DidlItem item && item.Resources.FirstOrDefault(r => r.ProtocolInfo.Protocol == "http-get"
            && r.Uri is { IsAbsoluteUri: true, Scheme: "http" or "https" }) is { } resource
            // The resource that was chosen comes first: the queue plays that one.
            ? new(resource.Uri, item with { Resources = [resource, .. item.Resources.Where(r => r != resource)] })
            : null;

    private static bool Runs(QueueEntry entry) =>
        !entry.Item!.UpnpClass.StartsWith("object.item.imageItem", StringComparison.Ordinal);

    private async Task PlayAsync(LibraryEntry entry)
    {
        Message = "";
        if (Playable(entry) is not { } chosen)
        {
            Message = "There is nothing to play here.";
            return;
        }
        try
        {
            // Through the control, so that connected controllers hear of it.
            // What is listed now of the same sort, from the chosen one on: a list that still loads gives what it has.
            // Pictures make a queue of their own, to leaf through and to run as a slideshow.
            var queue = new List<QueueEntry>();
            var index = 0;
            foreach (var listed in Entries.ToList())
            {
                if (listed == entry) index = queue.Count;
                if (Playable(listed) is { } playable && Runs(playable) == Runs(chosen)) queue.Add(playable);
            }
            await _control.PlayQueueAsync(queue, index, CancellationToken.None);
        }
        catch (UpnpException e)
        {
            Message = Short(e.Message);
        }
        catch (OperationCanceledException)
        {
            // Something else was started meanwhile.
        }
    }
}
