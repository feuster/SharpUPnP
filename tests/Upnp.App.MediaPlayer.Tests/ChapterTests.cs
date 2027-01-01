using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Upnp.App.MediaPlayer.ViewModels;
using Upnp.Client;
using Xunit;

namespace Upnp.App.MediaPlayer.Tests;

public sealed class ChapterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Chapters_are_the_places_else_every_five_minutes()
    {
        ChapterMark[] two = [new(0, "Intro"), new(100, "End"), new(9999, "Past the end")];

        Assert.Equal(two[..2], ChapterMarks.From(two, 1200));
        // One chapter says nothing.
        Assert.Equal([0, 300, 600, 900], ChapterMarks.From([new(0, "All")], 1200).Select(m => m.Start));
        Assert.Empty(ChapterMarks.From([], 300));
        Assert.Empty(ChapterMarks.From(two, 0));
    }

    [Fact]
    public async Task Pictures_come_nearest_first_and_a_press_jumps()
    {
        await using var control = new MediaRendererControl(new NullPlaybackBackend());
        using var transport = new TransportViewModel(control, a => a());
        await control.SetUriAsync(new("http://host/a.mkv"), null, Ct);
        await control.PlayAsync(Ct);
        var chapters = new FakeChapters();
        var bar = new ChaptersViewModel(chapters, transport, a => a(), frame => frame, () => true);
        transport.Position = 650;

        chapters.Fill([new(0, ""), new(300, ""), new(600, "Third")]);
        await bar.Loading;

        Assert.Equal([602, 302, 2], chapters.Asked);
        Assert.Equal(["0:00", "5:00", "10:00 Third"], bar.Items.Select(i => i.Label));
        Assert.All(bar.Items, item => Assert.NotNull(item.Picture));
        Assert.Equal([false, false, true], bar.Items.Select(i => i.IsCurrent));

        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)bar.Items[1].Jump).ExecuteAsync(null);
        Assert.InRange(control.Position.TotalSeconds, 300, 305);
        Assert.Equal([false, true, false], bar.Items.Select(i => i.IsCurrent));

        bar.IsSmall = true;
        Assert.Equal((true, false), (bar.ShowsToggle, bar.ShowsBar));
        bar.ToggleCommand.Execute(null);
        Assert.True(bar.ShowsBar);
    }

    [Fact]
    public async Task Two_pictures_that_do_not_come_end_the_asking()
    {
        await using var control = new MediaRendererControl(new NullPlaybackBackend());
        using var transport = new TransportViewModel(control, a => a());
        var chapters = new FakeChapters { Gives = false };
        var bar = new ChaptersViewModel(chapters, transport, a => a(), frame => frame, () => true);

        chapters.Fill([new(0, ""), new(300, ""), new(600, ""), new(900, "")]);
        await bar.Loading;

        Assert.Equal(2, chapters.Asked.Count);
        Assert.Equal(4, bar.Items.Count);
    }

    [Fact]
    public async Task Switched_off_nothing_is_asked_for()
    {
        await using var control = new MediaRendererControl(new NullPlaybackBackend());
        using var transport = new TransportViewModel(control, a => a());
        var chapters = new FakeChapters();
        var on = false;
        var bar = new ChaptersViewModel(chapters, transport, a => a(), frame => frame, () => on);

        chapters.Fill([new(0, ""), new(300, "")]);
        await bar.Loading;

        Assert.False(bar.HasItems);
        Assert.Empty(chapters.Asked);

        // Switched on while the film plays.
        on = true;
        bar.Refresh();
        await bar.Loading;
        Assert.Equal(2, chapters.Asked.Count);
    }

    [Fact]
    public async Task A_film_has_its_chapters_and_a_picture_of_each_place()
    {
        var folder = Directory.CreateTempSubdirectory("chapters").FullName;
        try
        {
            var film = await MakeAsync(folder);
            LibVlcPlaybackBackend backend;
            try
            {
                backend = new("--vout=dummy", "--aout=dummy", "--intf=dummy");
            }
            catch (LibVlcMissingException)
            {
                Assert.Skip("libvlc is not installed");
                return;
            }
            await using var _ = backend;
            using var server = new FilmServer(await File.ReadAllBytesAsync(film, Ct));
            var found = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            backend.MarksChanged += (_, _) => found.TrySetResult();

            await backend.LoadAsync(server.Address, null, Ct);
            await backend.PlayAsync(Ct);
            await found.Task.WaitAsync(TimeSpan.FromSeconds(20), Ct);

            Assert.Equal(["Opening", "Middle"], backend.Marks.Select(m => m.Title));
            var early = await backend.PictureAsync(2, Ct);
            var late = await backend.PictureAsync(42, Ct);
            Assert.Equal((240, 134), (early!.Width, early.Height));
            Assert.NotEqual(early.Pixels, late!.Pixels);

            await backend.StopAsync(Ct);
            Assert.Empty(backend.Marks);
            Assert.Null(await backend.PictureAsync(2, Ct));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    // A minute of test picture with two chapters, by ffmpeg where it is installed.
    private static async Task<string> MakeAsync(string folder)
    {
        var chapters = Path.Combine(folder, "chapters.txt");
        await File.WriteAllTextAsync(chapters, ";FFMETADATA1\n[CHAPTER]\nTIMEBASE=1/1\nSTART=0\nEND=30\ntitle=Opening\n"
            + "[CHAPTER]\nTIMEBASE=1/1\nSTART=30\nEND=60\ntitle=Middle\n", Ct);
        var film = Path.Combine(folder, "film.mkv");
        var start = new ProcessStartInfo("ffmpeg") { RedirectStandardError = true };
        foreach (var argument in new[] { "-v", "error", "-f", "lavfi", "-i", "testsrc=size=320x180:rate=5:duration=60",
            "-i", chapters, "-map_chapters", "1", "-c:v", "mpeg4", "-g", "25", film })
            start.ArgumentList.Add(argument);
        try
        {
            using var ffmpeg = Process.Start(start)!;
            var error = await ffmpeg.StandardError.ReadToEndAsync(Ct);
            await ffmpeg.WaitForExitAsync(Ct);
            Assert.True(ffmpeg.ExitCode == 0, error);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Assert.Skip("ffmpeg is not installed");
        }
        return film;
    }

    // One film, with the ranges a seek asks for.
    private sealed class FilmServer : IDisposable
    {
        private readonly HttpListener _listener = new();

        public FilmServer(byte[] film)
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            Address = new($"http://127.0.0.1:{port}/film.mkv");
            _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            _listener.Start();
            _ = ServeAsync(film);
        }

        public Uri Address { get; }

        public void Dispose() => _listener.Close();

        private async Task ServeAsync(byte[] film)
        {
            while (_listener.IsListening)
            {
                try
                {
                    var context = await _listener.GetContextAsync();
                    _ = SendAsync(context, film);
                }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
                {
                    return;
                }
            }
        }

        private static async Task SendAsync(HttpListenerContext context, byte[] film)
        {
            try
            {
                var response = context.Response;
                var start = 0;
                if (context.Request.Headers["Range"] is { } range && range.StartsWith("bytes=", StringComparison.Ordinal))
                {
                    start = int.Parse(range[6..].Split('-')[0]);
                    response.StatusCode = 206;
                    response.AddHeader("Content-Range", $"bytes {start}-{film.Length - 1}/{film.Length}");
                }
                response.ContentType = "video/x-matroska";
                response.ContentLength64 = film.Length - start;
                await response.OutputStream.WriteAsync(film.AsMemory(start));
                response.Close();
            }
            catch (Exception e) when (e is HttpListenerException or IOException or ObjectDisposedException)
            {
                // VLC closes connections as it likes.
            }
        }
    }

    private sealed class FakeChapters : IChapters
    {
        public IReadOnlyList<ChapterMark> Marks { get; private set; } = [];
        public List<double> Asked { get; } = [];
        public bool Gives { get; init; } = true;
        public event EventHandler? MarksChanged;

        public Task<Frame?> PictureAsync(double second, CancellationToken ct)
        {
            Asked.Add(second);
            return Task.FromResult<Frame?>(Gives ? new(1, 1, new byte[4]) : null);
        }

        public void Fill(ChapterMark[] marks)
        {
            Marks = marks;
            MarksChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
