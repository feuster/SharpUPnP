using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using Upnp.App.MediaPlayer.Services;
using Upnp.App.MediaPlayer.ViewModels;
using Upnp.App.MediaPlayer.Views;
using Upnp.Client;

namespace Upnp.App.MediaPlayer;

public sealed record Screen(NowPlayingViewModel NowPlaying, TransportViewModel Transport,
    NetworkStatusViewModel Network, LogViewModel Log, LibraryViewModel Library);

public sealed class App : Application
{
    private readonly Func<Window> _window;

    public App(string error) => _window = () => new Window
    {
        Title = "SharpUPnP Media Player",
        Width = 520,
        Height = 160,
        Content = new TextBlock { Text = error, Margin = new(24), TextWrapping = TextWrapping.Wrap },
    };

    public App(IMediaRendererControl control, IUpnpMediaRenderer renderer, LibVlcPlaybackBackend backend,
        LogBuffer log, Func<CancellationToken, Task<IReadOnlyList<LibraryServer>>> servers, Func<Task> leave) =>
        _window = () =>
        {
            Action<Action> post = a => Dispatcher.UIThread.Post(a);
            var screen = new Screen(new(control, post), new(control, post), new(renderer, post), new(log, post),
                new(servers, control));
            return new MainWindow(control, backend.Player, leave) { DataContext = screen };
        };

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            desktop.MainWindow = _window();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
