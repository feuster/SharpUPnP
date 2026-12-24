using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Upnp.Client;
using Upnp.Core;

namespace Upnp.App.MediaPlayer.ViewModels;

/// <summary>A media server on the network.</summary>
public sealed record LibraryServer(string Name,
    Func<string, CancellationToken, Task<IReadOnlyList<DidlObject>>> BrowseAsync);

/// <summary>A line of the library: a server, a folder or a file.</summary>
public sealed record LibraryEntry(string Title, bool IsFolder, LibraryServer Server, DidlObject? Object)
{
    public string Label => (IsFolder ? "▸ " : "") + (string.IsNullOrWhiteSpace(Title) ? "(no title)" : Title);
}

/// <summary>Browses media servers and plays a file, without a controller.</summary>
public sealed class LibraryViewModel : ObservableObject
{
    private readonly Func<CancellationToken, Task<IReadOnlyList<LibraryServer>>> _find;
    private readonly IMediaRendererControl _control;
    // The folders that lead to what is shown; empty at the list of servers.
    private readonly Stack<LibraryEntry> _path = new();
    private IReadOnlyList<LibraryEntry> _servers = [], _entries = [];
    private CancellationTokenSource _listing = new();
    private bool _isBusy;
    private string _message = "";

    public LibraryViewModel(Func<CancellationToken, Task<IReadOnlyList<LibraryServer>>> find,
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
    public string Message { get => _message; private set => SetProperty(ref _message, value); }
    public bool CanGoBack => _path.Count > 0;

    /// <summary>How long a list may take, all its pages together.</summary>
    public TimeSpan Limit { get; init; } = TimeSpan.FromMinutes(2);
    public string Path => string.Join(" / ", _path.Reverse().Select(e => e.Title));

    // Servers may send megabytes, which would freeze the window or push the list out of it.
    private static string Short(string text)
    {
        const int Most = 200;
        return Text.Clean(text.Length > Most ? text[..Most] : text);
    }

    private Task RefreshAsync()
    {
        _path.Clear();
        Moved();
        return ListAsync(async ct =>
        {
            var found = await _find(ct);
            return _servers = [.. found.Select(s => new LibraryEntry(Short(s.Name), true, s, null))];
        });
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
        // The servers are known already: nothing to wait for.
        return ListAsync(_ => Task.FromResult(_servers));
    }

    private void Moved()
    {
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(Path));
    }

    private Task BrowseAsync(LibraryEntry folder) => ListAsync(async ct =>
    {
        var objects = await folder.Server.BrowseAsync(folder.Object?.Id ?? "0", ct);
        return [.. objects.Select(o => new LibraryEntry(Short(o.Title), o is DidlContainer, folder.Server, o))];
    });

    private async Task ListAsync(Func<CancellationToken, Task<IReadOnlyList<LibraryEntry>>> list)
    {
        // Replaced before anything is awaited: a command that comes meanwhile then replaces this one.
        var before = _listing;
        var listing = _listing = new();
        Entries = [];
        Message = "";
        IsBusy = true;
        try
        {
            // What was asked before is of no interest any more.
            await before.CancelAsync();
            if (listing != _listing) return;
            listing.CancelAfter(Limit);
            var entries = await list(listing.Token);
            if (listing != _listing) return;
            Entries = entries;
            if (entries.Count == 0) Message = _path.Count == 0 ? "No media server found." : "This folder is empty.";
        }
        catch (Exception e)
        {
            // Whatever a server does: it ends as a line in the window.
            if (listing != _listing) return;
            UpnpDiagnostics.Report(e);
            var why = e is OperationCanceledException ? "The server takes too long." : Short(e.Message);
            Message = why.Length > 0 ? why : "The server could not be read.";
        }
        finally
        {
            if (listing == _listing) IsBusy = false;
        }
    }

    private async Task PlayAsync(LibraryEntry entry)
    {
        Message = "";
        var item = entry.Object as DidlItem;
        var resource = item?.Resources.FirstOrDefault(r => r.ProtocolInfo.Protocol == "http-get"
            && r.Uri is { IsAbsoluteUri: true, Scheme: "http" or "https" });
        if (resource is null)
        {
            Message = "There is nothing to play here.";
            return;
        }
        try
        {
            // Through the control, so that connected controllers hear of it.
            await _control.SetUriAsync(resource.Uri, DidlLiteSerializer.Write([item!]), CancellationToken.None);
            await _control.PlayAsync(CancellationToken.None);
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
