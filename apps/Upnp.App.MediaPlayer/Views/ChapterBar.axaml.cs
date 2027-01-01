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
    private bool _pressed;

    public ChapterBar()
    {
        AvaloniaXamlLoader.Load(this);
        _scroller = this.FindControl<ScrollViewer>("Scroller")!;
        // After a press the bar may go again, until the next key.
        AddHandler(Button.ClickEvent, (_, _) => _pressed = true);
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

    /// <summary>Someone is going through it with the keyboard.</summary>
    public bool HasKeyboard => !_pressed && _scroller.GetVisualDescendants().OfType<Button>()
        .Any(button => button.Classes.Contains(":focus-visible"));

    /// <summary>Brings the current place into view; also each time the controls come up.</summary>
    public void ShowCurrent() => Dispatcher.UIThread.Post(() =>
    {
        if (!IsEffectivelyVisible || HasKeyboard) return;
        _scroller.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(button => button.DataContext is ChapterItem { IsCurrent: true })?.BringIntoView();
    }, DispatcherPriority.Background);
}
