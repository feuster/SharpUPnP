using System.Net;
using Avalonia.Styling;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LibVLCSharp.Avalonia;
using SkiaSharp;
using Upnp.App.MediaPlayer.Services;
using Upnp.Client;
using Upnp.Core;
using VlcPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace Upnp.App.MediaPlayer.Views;

public sealed partial class MainWindow : Window
{
    private const int MaxArtBytes = 8 * 1024 * 1024;
    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxResponseContentBufferSize = MaxArtBytes,
        // Some hosts of station logos refuse a request that names no program.
        DefaultRequestHeaders = { { "User-Agent", ProductInfo.Name } },
    };

    // More than this is no cover, and decoding it would take the memory.
    private const long MaxArtPixels = 40_000_000;
    private const int ArtWidth = 600;

    // Below this, library and log beside each other leave no room for the picture.
    private const double TwoDrawers = 900;

    private readonly IMediaRendererControl _control;
    private readonly Func<Task> _leave;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly LocalMedia _local = new();
    // In full screen the controls come with a click or a key and go this long after the last action.
    private readonly DispatcherTimer _idle = new();
    private WindowState _windowed = WindowState.Normal;
    private bool _held;
    private MiniPlayerWindow? _mini;
    private Uri? _art;
    private bool _closing, _stopped;

    // The idle stage is black: it takes the colours of a dark theme, else those of "dark".
    private static void FollowTheme(ThemeVariantScope scope, Application app) => scope.RequestedThemeVariant =
        app.ActualThemeVariant.InheritVariant == ThemeVariant.Dark ? app.ActualThemeVariant : ThemeVariant.Dark;

    public MainWindow(IMediaRendererControl control, VlcPlayer player, Func<Task> leave, IReadOnlyList<string> open)
    {
        _control = control;
        _leave = leave;
        AvaloniaXamlLoader.Load(this);
        Title += " " + Banner.Version;
        var video = this.FindControl<VideoView>("Video")!;
        var library = this.FindControl<ToggleButton>("LibraryButton")!;
        var log = this.FindControl<ToggleButton>("LogButton")!;
        // The one opened last stays.
        library.IsCheckedChanged += (_, _) => MakeRoom(library, log);
        log.IsCheckedChanged += (_, _) => MakeRoom(log, library);
        SizeChanged += (_, _) =>
        {
            MakeRoom(library, log);
            // The web page's limits: 40 and 32 times its letters.
            if (Screen is { } screen) screen.Chapters.IsSmall = Bounds.Width <= 640 || Bounds.Height <= 512;
        };
        KeyDown += OnKey;
        var stage = Part<Panel>("Stage");
        var cover = Part<Image>("Cover");
        var idle = this.FindControl<ThemeVariantScope>("IdleScope")!;
        var app = Application.Current!;
        app.ActualThemeVariantChanged += (_, _) => FollowTheme(idle, app);
        FollowTheme(idle, app);
        var overlay = Part<Panel>("Overlay");
        // What lies on the video is a window of its own: keys pressed there do not reach this one.
        overlay.AttachedToVisualTree += (_, _) =>
        {
            if (GetTopLevel(overlay) is not { } top || top == this) return;
            top.KeyDown -= OnKey;
            top.KeyDown += OnKey;
        };
        foreach (var surface in new[] { stage, overlay })
        {
            // Not DoubleTapped: on the video it comes twice for one double click, and undoes itself.
            surface.AddHandler(PointerPressedEvent, (_, e) =>
            {
                _held = true;
                // The second click beside the controls, and not on the idle screen.
                if (e.ClickCount == 2 && (e.Source == surface || e.Source == cover)
                    && e.GetCurrentPoint(surface).Properties.IsLeftButtonPressed)
                    ToggleFullScreen();
                Wake();
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
            surface.AddHandler(PointerReleasedEvent, (_, _) => _held = false, RoutingStrategies.Tunnel,
                handledEventsToo: true);
            // Moving keeps the controls, but does not bring them up.
            surface.AddHandler(PointerMovedEvent, (_, _) =>
            {
                if (_idle.IsEnabled) Wake();
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
            surface.AddHandler(DragDrop.DropEvent, OnDrop);
        }
        AddHandler(DragDrop.DropEvent, OnDrop);
        _idle.Tick += (_, _) =>
        {
            // Not from under a finger that holds the bar still.
            if (!_held && !IsChoosing() && !Part<ChapterBar>("Chapters").HasKeyboard) ShowControls(false);
        };
        // Only an open window has something to draw into.
        Opened += (_, _) =>
        {
            video.MediaPlayer = player;
            if (Screen is not { } screen) return;
            // Only now can a picture be shown.
            if (open.Count > 0) _ = PlayPathsAsync(open);
            overlay.DataContext = screen;
            Part<Visualizer>("Field").Sound = screen.Sound;
            ApplyVisualizer();
            screen.NowPlaying.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(screen.NowPlaying.ShowsCover)) ApplyVisualizer();
                if (e.PropertyName == nameof(screen.NowPlaying.Art)) _ = ShowArtAsync(screen.NowPlaying.Art);
                if (e.PropertyName == nameof(screen.NowPlaying.IsIdle)) _ = LeaveWhenIdleAsync(screen);
                if (e.PropertyName == nameof(screen.NowPlaying.ShowsVideo) && _idle.IsEnabled) Wake();
            };
            _ = ShowArtAsync(screen.NowPlaying.Art);
            _timer.Tick += (_, _) => screen.Transport.Tick();
            _timer.Start();
        };
    }

    private Screen? Screen => DataContext as Screen;

    private T Part<T>(string name) where T : Control => this.FindControl<T>(name)!;

    private bool IsFullScreen => WindowState == WindowState.FullScreen;

    private void OnKey(object? sender, KeyEventArgs e)
    {
        Wake();
        switch (e.Key, e.KeyModifiers)
        {
            case (Key.F11, KeyModifiers.None):
                ToggleFullScreen();
                break;
            case (Key.Escape, KeyModifiers.None) when IsFullScreen:
                WindowState = _windowed;
                break;
            case (Key.O, KeyModifiers.Control):
                _ = OpenFilesAsync();
                break;
            // The lists leave Space unmarked although it selects in them.
            case (Key.Space, _) when e.Source is ListBox or ListBoxItem or ComboBox or ComboBoxItem:
                return;
            default:
                if (Screen is { } screen) e.Handled = Shortcuts.Handle(e.Key, e.KeyModifiers, screen.Transport);
                return;
        }
        e.Handled = true;
    }

    private void ToggleFullScreen()
    {
        if (IsFullScreen) WindowState = _windowed;
        // There is nothing to fill the screen with while nothing plays.
        else if (Screen?.NowPlaying.IsIdle == false) WindowState = WindowState.FullScreen;
    }

    // Also when the system changes the state.
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != WindowStateProperty) return;
        var (old, now) = change.GetOldAndNewValue<WindowState>();
        // Never back to minimised.
        if (old is WindowState.Normal or WindowState.Maximized) _windowed = old;
        var full = now == WindowState.FullScreen;
        foreach (var part in new[] { "Header", "Dock", "LibraryPane", "LogPane" })
            Part<Control>(part).IsVisible = !full;
        ShowControls(false);
        ApplyVisualizer();
        if (!full) return;
        // Keys keep arriving: what had the focus may be hidden now.
        Part<Panel>(Screen?.NowPlaying.ShowsVideo == true ? "Overlay" : "Stage").Focus();
        Wake();
    }

    // The visualizer in place of the cover, as the settings say.
    private void ApplyVisualizer()
    {
        if (Screen is not { } screen) return;
        var on = Settings.Visualizer != "off";
        // Also while a film plays: a station's copy begins before it is shown.
        if (screen.Sound is { } sound) sound.Analyse = on;
        var show = on && screen.NowPlaying.ShowsCover;
        var field = Part<Visualizer>("Field");
        field.Bars = Settings.Visualizer == "bars";
        field.IsVisible = show;
        PlaceField();
        Part<Image>("Cover").Opacity = show ? 0 : 1;
        Part<Border>("NoCover").Opacity = show ? 0 : 1;
        Part<Image>("SmallCover").IsVisible = show && !IsFullScreen;
        Part<Border>("SoundBanner").IsVisible = show && IsFullScreen;
    }

    private void OnSoundBars(object? sender, SizeChangedEventArgs e) => PlaceField();

    // In full screen the field stays above the banner and, while they show, the controls.
    private void PlaceField() => Part<Visualizer>("Field").Margin =
        new(0, 0, 0, IsFullScreen ? Part<StackPanel>("SoundBars").Bounds.Height : 0);

    // A list of the controls is open: they stay under it.
    private bool IsChoosing() => new[] { "VideoControls", "CoverControls" }.Any(name =>
        Part<Border>(name).GetVisualDescendants().OfType<ComboBox>().Any(list => list.IsDropDownOpen));

    private void Wake()
    {
        if (!IsFullScreen) return;
        _idle.Stop();
        _idle.Interval = TimeSpan.FromSeconds(Settings.HideSeconds);
        ShowControls(true);
        _idle.Start();
    }

    private void ShowControls(bool show)
    {
        var video = Screen?.NowPlaying.ShowsVideo == true;
        var came = show && !Part<Border>("VideoControls").IsVisible;
        Part<Border>("VideoControls").IsVisible = show && video;
        if (came && video) Part<ChapterBar>("Chapters").ShowCurrent();
        Part<Border>("CoverControls").IsVisible = show && !video;
        var cursor = !show && IsFullScreen ? new Cursor(StandardCursorType.None) : Cursor.Default;
        Part<Panel>("Stage").Cursor = Part<Panel>("Overlay").Cursor = cursor;
        if (show) return;
        _idle.Stop();
        // A hidden button must not be pressed by the next Space.
        if (IsFullScreen) Part<Panel>(video ? "Overlay" : "Stage").Focus();
    }

    // The end of a film, and why it did not play, would stay out of sight. Between two tracks it may be idle for a
    // moment.
    private async Task LeaveWhenIdleAsync(Screen screen)
    {
        if (!screen.NowPlaying.IsIdle) return;
        await Task.Delay(500);
        if (screen.NowPlaying.IsIdle && IsFullScreen) WindowState = _windowed;
    }

    private void OnFullScreen(object? sender, RoutedEventArgs e) => ToggleFullScreen();

    private void OnOpenFiles(object? sender, RoutedEventArgs e) => _ = OpenFilesAsync();

    private async Task OpenFilesAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new()
        {
            Title = L.T("Open files"),
            AllowMultiple = true,
            FileTypeFilter = [new(L.T("Music, video and pictures")) { Patterns = LocalMedia.Patterns }],
        });
        await PlayLocalAsync(files);
    }

    private async void OnOpenFolder(object? sender, RoutedEventArgs e) => await PlayLocalAsync(
        await StorageProvider.OpenFolderPickerAsync(new() { Title = L.T("Open folder"), AllowMultiple = false }));

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        await PlayLocalAsync(e.DataTransfer.TryGetFiles() ?? []);
    }

    private async Task PlayLocalAsync(IReadOnlyList<IStorageItem> items)
    {
        var paths = items.Select(item => item.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count > 0) await PlayPathsAsync(paths);
    }

    private async Task PlayPathsAsync(IReadOnlyList<string> paths)
    {
        if (Screen is not { } screen) return;
        var there = paths.Where(path => File.Exists(path) || Directory.Exists(path)).ToList();
        screen.Transport.Report(there.Count > 0 ? await _local.PlayAsync(there, _control) : L.F("Not found: {0}", paths[0]));
    }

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
        await TryAsync(() => _local.DisposeAsync().AsTask());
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
        // The visualizer shows it small: in a corner, and in the banner.
        var copies = new[] { Part<Image>("SmallCover"), Part<Image>("BannerCover") };
        cover.Source = null;
        foreach (var copy in copies) copy.Source = null;
        if (art is null) return;
        try
        {
            using var answer = await Client.GetAsync(art);
            // A file without a cover: nothing to report.
            if (answer.StatusCode == HttpStatusCode.NotFound) return;
            var bytes = await answer.EnsureSuccessStatusCode().Content.ReadAsByteArrayAsync();
            var picture = await Task.Run(() => Decode(bytes));
            // Another track may have come meanwhile.
            if (_art != art) return;
            cover.Source = picture;
            foreach (var copy in copies) copy.Source = picture;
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

    private void OnAbout(object? sender, RoutedEventArgs e) => _ = new AboutWindow().ShowDialog(this);

    private async void OnSettings(object? sender, RoutedEventArgs e)
    {
        await new SettingsWindow(Screen?.Network.Name ?? "").ShowDialog(this);
        Screen?.Chapters.Refresh();
        ApplyVisualizer();
    }
}
