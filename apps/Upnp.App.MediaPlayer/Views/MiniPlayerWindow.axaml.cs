using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Upnp.App.MediaPlayer.Views;

public sealed partial class MiniPlayerWindow : Window
{
    public MiniPlayerWindow() => AvaloniaXamlLoader.Load(this);
}
