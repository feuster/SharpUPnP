using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LibVLCSharp.Avalonia;
using SkiaSharp;
using Upnp.Client;
using Upnp.Core;
using VlcPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace Upnp.App.MediaPlayer.Views;

public sealed partial class MainWindow : Window
{
    private const int MaxArtBytes = 8 * 1024 * 1024;
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = MaxArtBytes };

    // More than this is no cover, and decoding it would take the memory.
    private const long MaxArtPixels = 40_000_000;
    private const int ArtWidth = 600;

    // Below this, library and log beside each other leave no room for the picture.
    private const double TwoDrawers = 900;

    private readonly IMediaRendererControl _control;
    private readonly Func<Task> _leave;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private MiniPlayerWindow? _mini;
    private Uri? _art;
    private bool _closing, _stopped;

    public MainWindow(IMediaRendererControl control, VlcPlayer player, Func<Task> leave)
    {
        _control = control;
        _leave = leave;
        AvaloniaXamlLoader.Load(this);
        var video = this.FindControl<VideoView>("Video")!;
        var library = this.FindControl<ToggleButton>("LibraryButton")!;
        var log = this.FindControl<ToggleButton>("LogButton")!;
        // The one opened last stays.
        library.IsCheckedChanged += (_, _) => MakeRoom(library, log);
        log.IsCheckedChanged += (_, _) => MakeRoom(log, library);
        SizeChanged += (_, _) => MakeRoom(library, log);
        KeyDown += (_, e) =>
        {
            // The lists leave Space unmarked although it selects in them.
            if (e is { Key: Key.Space, Source: ListBox or ListBoxItem }) return;
            if (Screen is { } screen) e.Handled = Shortcuts.Handle(e.Key, e.KeyModifiers, screen.Transport);
        };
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

    private void MakeRoom(ToggleButton keep, ToggleButton other)
    {
        if (Bounds.Width < TwoDrawers && keep.IsChecked == true) other.IsChecked = false;
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        // Holding the window would hold up the sign-out.
        if (_stopped || e.CloseReason == WindowCloseReason.OSShutdown) return;
        // Playback ends while the video window still exists and the UI still answers.
        e.Cancel = true;
        // Leaving the network asks for the window to be closed, too.
        if (_closing) return;
        _closing = true;
        _timer.Stop();
        // First off the network, or a controller could start something again.
        await TryAsync(_leave);
        await TryAsync(() => _control.StopAsync(CancellationToken.None));
        _stopped = true;
        Close();
    }

    private static async Task TryAsync(Func<Task> step)
    {
        try
        {
            await Task.Run(step).WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception x)
        {
            // Nothing was loaded, or it hangs: the window closes all the same.
            if (x is not UpnpException) UpnpDiagnostics.Report(x);
        }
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
            var picture = await Task.Run(() => Decode(bytes));
            // Another track may have come meanwhile.
            if (_art == art) cover.Source = picture;
        }
        catch (Exception e)
        {
            // Whatever a server sends: a missing cover is not worth more.
            UpnpDiagnostics.Report(e);
        }
    }

    private static Bitmap? Decode(byte[] bytes)
    {
        // The size is in the header: asked before anything is decoded.
        var size = SKBitmap.DecodeBounds(bytes);
        if ((long)size.Width * size.Height is <= 0 or > MaxArtPixels) return null;
        var content = new MemoryStream(bytes);
        // Only scaled down: a narrow, tall picture would grow out of all bounds.
        return size.Width > ArtWidth ? Bitmap.DecodeToWidth(content, ArtWidth) : new Bitmap(content);
    }

    private void OnOpenLibrary(object? sender, RoutedEventArgs e)
    {
        var button = this.FindControl<ToggleButton>("LibraryButton")!;
        button.IsChecked = true;
        OnLibrary(button, e);
        // The button that was pressed stays behind the drawer: the keyboard goes on where the list is.
        button.Focus(NavigationMethod.Tab);
    }

    // The servers are looked for when the library is opened for the first time.
    private void OnLibrary(object? sender, RoutedEventArgs e)
    {
        // Not when the drawer is closed.
        if (sender is ToggleButton { IsChecked: true }
            && Screen is { Library: { IsBusy: false, Entries.Count: 0, CanGoBack: false } library })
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
