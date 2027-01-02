using System.Net;
using System.Net.Sockets;
using System.Text;
using Xunit;

namespace Upnp.Server.Tests;

/// <summary>"api/song": the server asks a station of a playlist what it plays.</summary>
public class SongTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("StreamTitle='Band - It's On';StreamUrl='';", """{"title":"Band - It\u0027s On"}""")]
    [InlineData("", "{}")]
    public async Task The_first_block_of_a_station_gives_the_song(string block, string answer)
    {
        using var station = new Station("icy-metaint: 8\r\n", Sound(8, block));
        using var radio = await Radio.StartAsync(station.Url);

        Assert.Equal(answer, await radio.SongAsync());
    }

    [Theory]
    [InlineData("")]
    [InlineData("icy-metaint: 2000000\r\n")]
    [InlineData("icy-metaint: 0\r\n")]
    public async Task A_station_without_usable_titles_is_not_asked_again(string header)
    {
        using var station = new Station(header, new byte[100]);
        using var radio = await Radio.StartAsync(station.Url);

        Assert.Equal("""{"none":true}""", await radio.SongAsync());
    }

    [Fact]
    public async Task A_silent_station_is_given_up()
    {
        using var station = new Station("icy-metaint: 8\r\n", new byte[2]);
        using var radio = await Radio.StartAsync(station.Url);
        radio.Web.SongLimit = TimeSpan.FromMilliseconds(300);

        Assert.Null(await radio.SongAsync());
    }

    [Fact]
    public async Task Viewers_of_one_station_share_one_request()
    {
        using var station = new Station("icy-metaint: 8\r\n", Sound(8, "StreamTitle='x';"));
        using var radio = await Radio.StartAsync(station.Url);

        await Task.WhenAll(radio.SongAsync(), radio.SongAsync());
        await radio.SongAsync();

        Assert.Equal(1, station.Asked);
    }

    [Fact]
    public async Task Only_stations_of_the_library_are_asked()
    {
        using var folder = new MediaFolder();
        folder.Song("a.wav", "Song", "Artist", "Album", 1);
        var library = new FolderLibrary(new() { Folders = { folder.Root } });
        await library.ScanAsync(Ct);
        var web = new WebLibrary(library, new NoPages());
        var file = (await library.SearchAsync("0", SearchCriteria.Parse("dc:title contains \"Song\""), 0, 1, [], Ct))
            .Objects[0].Id;

        foreach (var id in new[] { file, "nope", "http://127.0.0.1/" })
            Assert.Null(await web.GetAsync("api/song", new Dictionary<string, string> { ["id"] = id }, Ct));
    }

    private static byte[] Sound(int interval, string block)
    {
        var text = new byte[(block.Length + 15) / 16 * 16];
        Encoding.UTF8.GetBytes(block, text);
        return [.. new byte[interval], (byte)(text.Length / 16), .. text];
    }

    private sealed class Radio(MediaFolder folder, WebLibrary web, string id) : IDisposable
    {
        public WebLibrary Web => web;

        public static async Task<Radio> StartAsync(string url)
        {
            var folder = new MediaFolder();
            File.WriteAllText(Path.Combine(folder.Root, "radio.m3u"), $"#EXTM3U\n#EXTINF:-1,Station\n{url}\n");
            var library = new FolderLibrary(new() { Folders = { folder.Root } });
            await library.ScanAsync(Ct);
            var found = await library.SearchAsync("0", SearchCriteria.Parse("dc:title contains \"Station\""), 0, 1, [], Ct);
            return new(folder, new WebLibrary(library, new NoPages()), found.Objects[0].Id);
        }

        public async Task<string?> SongAsync()
        {
            var content = await web.GetAsync("api/song", new Dictionary<string, string> { ["id"] = id }, Ct);
            return content is null ? null : Encoding.UTF8.GetString(content.Body.Span);
        }

        public void Dispose() => folder.Dispose();
    }

    /// <summary>Answers every request with the headers and bytes, then stays silent with the connection open.</summary>
    private sealed class Station : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<TcpClient> _clients = [];
        private int _asked;

        public Station(string headers, byte[] body)
        {
            _listener.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/live";
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    var client = await _listener.AcceptTcpClientAsync();
                    _clients.Add(client);
                    Interlocked.Increment(ref _asked);
                    var stream = client.GetStream();
                    _ = await stream.ReadAsync(new byte[4096]);
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 200 OK\r\nContent-Type: audio/mpeg\r\n{headers}\r\n"));
                    await stream.WriteAsync(body);
                }
            });
        }

        public string Url { get; }
        public int Asked => _asked;

        public void Dispose()
        {
            _listener.Stop();
            foreach (var client in _clients) client.Dispose();
        }
    }
}
