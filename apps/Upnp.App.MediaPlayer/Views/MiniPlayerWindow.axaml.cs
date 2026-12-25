using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Upnp.App.MediaPlayer.Views;

public sealed partial class MiniPlayerWindow : Window
{
    public MiniPlayerWindow()
    {
        AvaloniaXamlLoader.Load(this);
        Title += " " + Banner.Version;
        KeyDown += (_, e) =>
        {
            if (DataContext is Screen screen) e.Handled = Shortcuts.Handle(e.Key, e.KeyModifiers, screen.Transport);
        };
    }
}
