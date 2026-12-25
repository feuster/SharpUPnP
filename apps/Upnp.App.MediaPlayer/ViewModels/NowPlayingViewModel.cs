using CommunityToolkit.Mvvm.ComponentModel;
using Upnp.Client;

namespace Upnp.App.MediaPlayer.ViewModels;

/// <summary>What is loaded.</summary>
public sealed class NowPlayingViewModel : ObservableObject, IDisposable
{
    private readonly IMediaRendererControl _control;
    private readonly Action<Action> _post;
    private string _title = "", _details = "", _address = "";
    private Uri? _art;
    private bool _showsVideo, _showsCover, _idle;

    public NowPlayingViewModel(IMediaRendererControl control, Action<Action> post)
    {
        _control = control;
        _post = post;
        control.StateChanged += OnState;
        Apply();
    }

    public string Title { get => _title; private set => SetProperty(ref _title, value); }
    public string Details { get => _details; private set => SetProperty(ref _details, value); }
    public string Address { get => _address; private set => SetProperty(ref _address, value); }

    /// <summary>The cover, from the web only.</summary>
    public Uri? Art { get => _art; private set => SetProperty(ref _art, value); }

    /// <summary>False for sound, where the cover takes the place of the picture.</summary>
    public bool ShowsVideo { get => _showsVideo; private set => SetProperty(ref _showsVideo, value); }

    public bool ShowsCover { get => _showsCover; private set => SetProperty(ref _showsCover, value); }

    /// <summary>Nothing plays: the stage tells how to play something.</summary>
    public bool IsIdle { get => _idle; private set => SetProperty(ref _idle, value); }

    public void Dispose() => _control.StateChanged -= OnState;

    private void OnState(object? sender, RendererState state) => _post(Apply);

    private void Apply()
    {
        var state = _control.State;
        var item = state.Metadata;
        var name = state.Uri is { } uri ? Uri.UnescapeDataString(uri.Segments[^1].TrimEnd('/')) : "";
        Title = Text.Clean(string.IsNullOrWhiteSpace(item?.Title) ? name : item.Title);
        Details = Text.Clean(string.Join(" · ", new[] { item?.Artist ?? item?.Creator, item?.Album }
            .Where(s => !string.IsNullOrWhiteSpace(s))));
        // Of a local file the address says nothing.
        Address = state.Uri is { IsLoopback: false } address ? Text.Clean(address.AbsoluteUri) : "";
        Art = item?.AlbumArtUri is { IsAbsoluteUri: true, Scheme: "http" or "https" } art ? art : null;
        IsIdle = state.Transport is TransportState.NoMediaPresent or TransportState.Stopped;
        ShowsVideo = !IsIdle
            && item?.UpnpClass.StartsWith("object.item.audioItem", StringComparison.Ordinal) != true;
        ShowsCover = !IsIdle && !ShowsVideo;
    }
}
