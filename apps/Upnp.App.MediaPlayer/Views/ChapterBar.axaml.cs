using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Upnp.App.MediaPlayer.ViewModels;

namespace Upnp.App.MediaPlayer.Views;

public sealed partial class ChapterBar : UserControl
{
    private readonly ScrollViewer _scroller;
    private readonly Button _earlier, _later;
    private bool _pressed;

    public ChapterBar()
    {
        AvaloniaXamlLoader.Load(this);
        _scroller = this.FindControl<ScrollViewer>("Scroller")!;
        _earlier = this.FindControl<Button>("Earlier")!;
        _later = this.FindControl<Button>("Later")!;
        _scroller.ScrollChanged += (_, _) => ShowArrows();
        // After a press the bar may go again, until the next key.
        // The arrows are pressed again and again: with a key they stay.
        AddHandler(Button.ClickEvent, (_, e) => _pressed = e.Source != _earlier && e.Source != _later);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Space)) _pressed = false;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // A mouse wheel turns up and down; the bar lies sideways.
        _scroller.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            _scroller.Offset = _scroller.Offset.WithX(_scroller.Offset.X - (e.Delta.X + e.Delta.Y) * 80);
            e.Handled = true;
        });
        // Brought up, it shows where the film is.
        _scroller.PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty) ShowCurrent();
        };
        EffectiveViewportChanged += (_, _) => ShowCurrent();
    }

    private void OnShift(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var way = sender == _earlier ? -1 : 1;
        var most = Math.Max(0, _scroller.Extent.Width - _scroller.Viewport.Width);
        _scroller.Offset = _scroller.Offset.WithX(
            Math.Clamp(_scroller.Offset.X + way * _scroller.Viewport.Width * .8, 0, most));
    }

    private void ShowArrows()
    {
        // Against the room with and without them, else they would come and go by turns.
        var room = _scroller.Viewport.Width + (_earlier.IsVisible ? _earlier.Bounds.Width + _later.Bounds.Width + 24 : 0);
        _earlier.IsVisible = _later.IsVisible = _scroller.Extent.Width > room + 1;
        _earlier.IsEnabled = _scroller.Offset.X > 1;
        _later.IsEnabled = _scroller.Offset.X < _scroller.Extent.Width - _scroller.Viewport.Width - 1;
    }

    /// <summary>Someone is going through it with the keyboard.</summary>
    public bool HasKeyboard => !_pressed && this.GetVisualDescendants().OfType<Button>()
        .Any(button => button.Classes.Contains(":focus-visible"));

    /// <summary>Brings the current place into view; also each time the controls come up.</summary>
    public void ShowCurrent() => Dispatcher.UIThread.Post(() =>
    {
        if (!IsEffectivelyVisible || HasKeyboard) return;
        _scroller.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(button => button.DataContext is ChapterItem { IsCurrent: true })?.BringIntoView();
    }, DispatcherPriority.Background);
}
