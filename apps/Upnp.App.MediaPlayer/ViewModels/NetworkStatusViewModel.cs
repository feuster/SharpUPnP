using CommunityToolkit.Mvvm.ComponentModel;
using Upnp.Client;
using Upnp.Hosting;

namespace Upnp.App.MediaPlayer.ViewModels;

/// <summary>The status bar: under which name and address the player is found, and who is listening.</summary>
public sealed class NetworkStatusViewModel : ObservableObject, IDisposable
{
    private readonly IUpnpMediaRenderer _renderer;
    private readonly Action<Action> _post;
    private IHostedUpnpDevice? _device;
    private string _address = L.T("Not on the network"), _controllers = "";

    public NetworkStatusViewModel(IUpnpMediaRenderer renderer, Action<Action> post)
    {
        _renderer = renderer;
        _post = post;
        Name = Text.Clean(renderer.FriendlyName);
        renderer.Started += OnStarted;
        Apply();
    }

    public string Name { get; }
    public string Address { get => _address; private set => SetProperty(ref _address, value); }
    public string Controllers { get => _controllers; private set => SetProperty(ref _controllers, value); }

    public void Dispose()
    {
        _renderer.Started -= OnStarted;
        if (_device is not null) _device.Changed -= OnChanged;
    }

    private void OnStarted(object? sender, EventArgs e) => _post(Apply);

    private void OnChanged(object? sender, EventArgs e) => _post(Apply);

    private void Apply()
    {
        if (_device is null && _renderer.Device is { } device)
        {
            _device = device;
            device.Changed += OnChanged;
        }
        if (_device is null) return;
        var locations = _device.Locations;
        // IPv4 is what a person recognises; the others only when there is nothing else.
        var usual = locations.Where(l => l.HostNameType == UriHostNameType.IPv4).ToList();
        if (usual.Count > 0) locations = usual;
        Address = locations.Count == 0
            ? L.T("Not on the network")
            : string.Join(", ", locations.Select(l => l.Authority));
        var controllers = _device.Subscribers.Distinct().ToList();
        Controllers = controllers.Count == 0
            ? L.T("No controller connected")
            : L.F("Controllers: {0}", string.Join(", ", controllers));
    }
}
