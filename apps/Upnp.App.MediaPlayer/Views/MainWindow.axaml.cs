using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LibVLCSharp.Avalonia;
using Upnp.Client;
using Upnp.Core;
using VlcPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace Upnp.App.MediaPlayer.Views;

public sealed partial class MainWindow : Window
{
    private const int MaxArtBytes = 8 * 1024 * 1024;
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = MaxArtBytes };

    private readonly IMediaRendererControl _control;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private MiniPlayerWindow? _mini;
    private Uri? _art;
    private bool _stopped;

    public MainWindow(IMediaRendererControl control, VlcPlayer player)
    {
        _control = control;
        AvaloniaXamlLoader.Load(this);
        var video = this.FindControl<VideoView>("Video")!;
        // Only an open window has something to draw into.
        Opened += (_, _) =>
        {
            video.MediaPlayer = player;
            if (Screen is not { } screen) return;
            screen.NowPlaying.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(screen.NowPlaying.Art)) _ = ShowArtAsync(screen.NowPlaying.Art);
            };
            _ = ShowArtAsync(screen.NowPlaying.Art);
            _timer.Tick += (_, _) => screen.Transport.Tick();
            _timer.Start();
        };
    }

    private Screen? Screen => DataContext as Screen;

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_stopped) return;
        // Playback ends while the video window still exists and the UI still answers.
        e.Cancel = true;
        _timer.Stop();
        try
        {
            await Task.Run(() => _control.StopAsync(CancellationToken.None)).WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception x) when (x is UpnpException or TimeoutException or OperationCanceledException)
        {
            // Nothing was loaded, or it hangs: the window closes all the same.
        }
        _stopped = true;
        Close();
    }

    private async Task ShowArtAsync(Uri? art)
    {
        _art = art;
        var cover = this.FindControl<Image>("Cover")!;
        cover.Source = null;
        if (art is null) return;
        try
        {
            var bytes = await Client.GetByteArrayAsync(art);
            // Another track may have come meanwhile.
            if (_art == art) cover.Source = Bitmap.DecodeToWidth(new MemoryStream(bytes), 600);
        }
        catch (Exception e)
        {
            // Whatever a server sends: a missing cover is not worth more.
            UpnpDiagnostics.Report(e);
        }
    }

    // The servers are looked for when the library is opened for the first time.
    private void OnLibrary(object? sender, RoutedEventArgs e)
    {
        if (Screen is { Library: { IsBusy: false, Entries.Count: 0, CanGoBack: false } library })
            library.RefreshCommand.Execute(null);
    }

    private void OnMiniPlayer(object? sender, RoutedEventArgs e)
    {
        if (_mini is null)
        {
            _mini = new MiniPlayerWindow { DataContext = DataContext };
            _mini.Closed += (_, _) => _mini = null;
            // Without an owner: it stays when the main window is minimised.
            _mini.Show();
        }
        else _mini.Activate();
    }

    private void OnSettings(object? sender, RoutedEventArgs e) =>
        _ = new SettingsWindow(Screen?.Network.Name ?? "").ShowDialog(this);
}
