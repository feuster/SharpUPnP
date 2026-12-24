using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace Upnp.App.MediaPlayer.Views;

public sealed partial class TransportBar : UserControl
{
    public TransportBar()
    {
        AvaloniaXamlLoader.Load(this);
        // While the slider is held, the time played does not move it.
        var seek = this.FindControl<SeekSlider>("Seek")!;
        seek.AutomationSeekStarted += (_, _) => Transport?.BeginSeek();
        seek.AutomationSeekEnded += (_, _) => _ = Transport?.EndSeekAsync();
        seek.AddHandler(PointerPressedEvent, (_, _) => Transport?.BeginSeek(), RoutingStrategies.Tunnel);
        seek.AddHandler(PointerReleasedEvent, (_, _) => _ = Transport?.EndSeekAsync(), RoutingStrategies.Tunnel);
        // A lost capture reaches the thumb only, which then ends its drag.
        seek.AddHandler(Thumb.DragCompletedEvent, (_, _) => _ = Transport?.EndSeekAsync(), handledEventsToo: true);
        seek.AddHandler(KeyDownEvent, (_, e) =>
        {
            // With a modifier the key is a shortcut, not a move of the slider.
            if (e.KeyModifiers == KeyModifiers.None && Moves(e.Key)) Transport?.BeginSeek();
        }, RoutingStrategies.Tunnel);
        seek.AddHandler(KeyUpEvent, (_, e) =>
        {
            if (Moves(e.Key)) _ = Transport?.EndSeekAsync();
        }, RoutingStrategies.Tunnel);
    }

    private ViewModels.TransportViewModel? Transport => (DataContext as Screen)?.Transport;

    private static bool Moves(Key key) =>
        key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown;
}
