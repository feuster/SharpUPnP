using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace Upnp.App.MediaPlayer.Views;

public sealed partial class TransportBar : UserControl
{
    private readonly Button _playPause;

    public TransportBar()
    {
        AvaloniaXamlLoader.Load(this);
        _playPause = this.FindControl<Button>("PlayPause")!;

        // While the slider is held, the time played does not move it.
        var seek = this.FindControl<Slider>("Seek")!;
        seek.AddHandler(PointerPressedEvent, (_, _) => Transport?.BeginSeek(), RoutingStrategies.Tunnel);
        seek.AddHandler(PointerReleasedEvent, (_, _) => _ = Transport?.EndSeekAsync(), RoutingStrategies.Tunnel);
        seek.AddHandler(PointerCaptureLostEvent, (_, _) => _ = Transport?.EndSeekAsync(), RoutingStrategies.Tunnel);
        seek.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (Moves(e.Key)) Transport?.BeginSeek();
        }, RoutingStrategies.Tunnel);
        seek.AddHandler(KeyUpEvent, (_, e) =>
        {
            if (Moves(e.Key)) _ = Transport?.EndSeekAsync();
        }, RoutingStrategies.Tunnel);
    }

    private ViewModels.TransportViewModel? Transport => (DataContext as Screen)?.Transport;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Transport is not { } transport) return;
        transport.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(transport.IsPlaying)) Label(transport.IsPlaying);
        };
        Label(transport.IsPlaying);
    }

    private void Label(bool playing) => _playPause.Content = playing ? "Pause" : "Play";

    private static bool Moves(Key key) =>
        key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown;
}
