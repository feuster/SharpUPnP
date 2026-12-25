using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Upnp.App.MediaPlayer.Views;

namespace Upnp.App.Controller.Gui;

public sealed partial class MainWindow : Window
{
    private const int VolumeStep = 5;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    public MainWindow()
    {
        AvaloniaXamlLoader.Load(this);
        var list = this.FindControl<ListBox>("Entries")!;
        list.DoubleTapped += (_, e) => Open(list, e.Source);
        list.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            Open(list, e.Source);
            e.Handled = true;
        // The list marks Enter as its own, to select.
        }, handledEventsToo: true);

        var seek = this.FindControl<SeekSlider>("Seek")!;
        seek.AutomationSeekStarted += (_, _) => Model?.BeginSeek();
        seek.AutomationSeekEnded += (_, _) => _ = Model?.EndSeekAsync();
        seek.AddHandler(PointerPressedEvent, (_, _) => Model?.BeginSeek(), RoutingStrategies.Tunnel);
        seek.AddHandler(PointerReleasedEvent, (_, _) => _ = Model?.EndSeekAsync(), RoutingStrategies.Tunnel);
        seek.AddHandler(Thumb.DragCompletedEvent, (_, _) => _ = Model?.EndSeekAsync(), handledEventsToo: true);
        seek.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers == KeyModifiers.None && Moves(e.Key)) Model?.BeginSeek();
        }, RoutingStrategies.Tunnel);
        seek.AddHandler(KeyUpEvent, (_, e) =>
        {
            if (Moves(e.Key)) _ = Model?.EndSeekAsync();
        }, RoutingStrategies.Tunnel);

        KeyDown += OnKey;
        _timer.Tick += (_, _) => _ = Model?.PollAsync();
        Opened += (_, _) =>
        {
            _timer.Start();
            Model?.RefreshCommand.Execute(null);
        };
        Closed += (_, _) => _timer.Stop();
    }

    private ControllerViewModel? Model => DataContext as ControllerViewModel;

    // Not a double click beside the entries: that would play whatever is selected.
    private void Open(ListBox list, object? source)
    {
        if ((source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { DataContext: Entry entry })
            Model?.OpenCommand.Execute(entry);
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (Model is not { CanControl: true } model) return;
        switch (e.Key, e.KeyModifiers)
        {
            // The lists use Space themselves.
            case (Key.Space, KeyModifiers.None) when e.Source is not (ListBoxItem or ComboBox or ComboBoxItem):
                if (model.PlayPauseCommand.CanExecute(null)) model.PlayPauseCommand.Execute(null);
                break;
            case (Key.M, KeyModifiers.Control) when model.HasVolume:
                model.MuteCommand.Execute(null);
                break;
            case (Key.Up or Key.Down, KeyModifiers.Control) when model.HasVolume:
                model.Volume = Math.Clamp(model.Volume + (e.Key == Key.Up ? VolumeStep : -VolumeStep), 0, 100);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private static bool Moves(Key key) =>
        key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown;
}
