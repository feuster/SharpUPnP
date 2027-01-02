using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Upnp.App.MediaPlayer.Services;
using Upnp.App.MediaPlayer.ViewModels;
using Upnp.App.MediaPlayer.Views;
using Upnp.Client;

namespace Upnp.App.MediaPlayer;

public sealed record Screen(NowPlayingViewModel NowPlaying, TransportViewModel Transport,
    NetworkStatusViewModel Network, LogViewModel Log, LibraryViewModel Library, ChaptersViewModel Chapters,
    ISound? Sound = null);

public sealed class App : Application
{
    private readonly Func<Window> _window;

    public App(string error) => _window = () => new Window
    {
        Title = "SharpUPnP Media Player " + Banner.Version,
        Width = 520,
        Height = 160,
        Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://Upnp.App.MediaPlayer/Assets/icon.ico"))),
        Content = new TextBlock { Text = error, Margin = new(24), TextWrapping = TextWrapping.Wrap },
    };

    public App(IMediaRendererControl control, IUpnpMediaRenderer renderer, LibVlcPlaybackBackend backend,
        LogBuffer log, Func<CancellationToken, IAsyncEnumerable<LibraryServer>> servers, Func<Task> leave,
        IReadOnlyList<string> open) =>
        _window = () =>
        {
            Action<Action> post = a => Dispatcher.UIThread.Post(a);
            var transport = new TransportViewModel(control, post, backend);
            var screen = new Screen(new(control, post, backend), transport, new(renderer, post), new(log, post),
                new(servers, control), new(backend, transport, post, Draw, () => Settings.ChapterBar), backend);
            return new MainWindow(control, backend.Player, leave, open) { DataContext = screen };
        };

    private static Bitmap Draw(Frame frame)
    {
        var pixels = System.Runtime.InteropServices.GCHandle.Alloc(frame.Pixels,
            System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            // The bitmap takes a copy.
            return new(PixelFormat.Bgra8888, AlphaFormat.Opaque, pixels.AddrOfPinnedObject(),
                new(frame.Width, frame.Height), new(96, 96), frame.Width * 4);
        }
        finally
        {
            pixels.Free();
        }
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        ThemeWindows.Register(this);
    }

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
