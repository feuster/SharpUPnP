using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Upnp.Core;
using Upnp.WebServer;
using Xunit;

namespace Upnp.Server.Tests;

/// <summary>Changing the media folders: by the web interface and by FTP, through one store.</summary>
public sealed class FileAccessTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly MediaFolder _folder = new();
    private readonly List<string> _changed = [];
    private readonly FileStore _files;

    public FileAccessTests()
    {
        _folder.File("sub/a.wav", MediaFolder.Wav());
        Directory.CreateDirectory(_folder.Outside);
        File.WriteAllBytes(Path.Combine(_folder.Outside, "secret.wav"), MediaFolder.Wav());
        _files = new([_folder.Root], _changed.Add, NullLogger.Instance);
    }

    public void Dispose() => _folder.Dispose();

    private static MemoryStream Content => new(MediaFolder.Wav());

    [Theory]
    [InlineData("/root/../../outside/secret.wav")]
    [InlineData("/../outside/secret.wav")]
    [InlineData("/root/sub/../../../outside/secret.wav")]
    public void No_path_leaves_a_share(string path)
    {
        var normal = FileStore.Normalize("/", path);
        Assert.Null(_files.Find(normal));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../x.wav")]
    [InlineData("a\\b.wav")]
    [InlineData("a.wav:stream")]
    [InlineData("CON.wav")]
    [InlineData("com1.mp3")]
    [InlineData(".hidden.wav")]
    [InlineData("a.wav ")]
    [InlineData("a.wav.")]
    [InlineData("")]
    public async Task A_name_that_is_not_one_file_is_refused(string name)
    {
        Assert.Equal(FileResult.BadName, await _files.SaveAsync(_folder.Root, name, Content, null, Ct));
        Assert.Empty(_changed);
    }

    [Fact]
    public async Task Only_what_the_server_shows_is_taken_and_nothing_is_overwritten()
    {
        Assert.Equal(FileResult.BadType, await _files.SaveAsync(_folder.Root, "x.exe", Content, null, Ct));
        Assert.Equal(FileResult.Ok, await _files.SaveAsync(_folder.Root, "new.wav", Content, null, Ct));
        Assert.Equal(FileResult.Exists, await _files.SaveAsync(_folder.Root, "new.wav", Content, null, Ct));
        Assert.Equal(FileResult.NotFound, await _files.SaveAsync(_folder.Outside, "new.wav", Content, null, Ct));
        Assert.Equal([_folder.Root], _changed);
    }

    [Fact]
    public async Task A_file_that_is_cut_off_leaves_nothing_behind()
    {
        Assert.Equal(FileResult.Incomplete,
            await _files.SaveAsync(_folder.Root, "cut.wav", Content, MediaFolder.Wav().Length + 1, Ct));
        Assert.Equal(["sub"], Directory.EnumerateFileSystemEntries(_folder.Root).Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_link_leads_nowhere()
    {
        var link = Path.Combine(_folder.Root, "out");
        // A junction needs no rights on Windows, a symbolic link does.
        if (OperatingSystem.IsWindows())
            System.Diagnostics.Process.Start("cmd.exe", ["/c", "mklink", "/J", link, _folder.Outside])!.WaitForExit();
        else
            Directory.CreateSymbolicLink(link, _folder.Outside);
        Assert.True(File.Exists(Path.Combine(link, "secret.wav")));
        Assert.Null(_files.Find("/root/out/secret.wav"));
        Assert.Equal(FileResult.NotFound, await _files.SaveAsync(link, "new.wav", Content, null, Ct));
        Assert.Equal(FileResult.NotFound, _files.Delete(Path.Combine(link, "secret.wav")));
        Assert.True(File.Exists(Path.Combine(_folder.Outside, "secret.wav")));
    }

    [Fact]
    public void A_share_stays_and_only_an_empty_folder_goes()
    {
        Assert.Equal(FileResult.Denied, _files.RemoveFolder(_folder.Root));
        Assert.Equal(FileResult.NotEmpty, _files.RemoveFolder(Path.Combine(_folder.Root, "sub")));
        Assert.Equal(FileResult.Ok, _files.CreateFolder(_folder.Root, "empty"));
        Assert.Equal(FileResult.Ok, _files.RemoveFolder(Path.Combine(_folder.Root, "empty")));
    }

    [Fact]
    public async Task Guessing_is_stopped_and_the_right_password_is_not_let_in_meanwhile()
    {
        var guard = new LoginGuard("me", PasswordHash.Create("geheim ü"), NullLogger.Instance);
        var source = IPAddress.Parse("192.168.1.2");
        Assert.Equal(LoginResult.Ok, await guard.CheckAsync(source, "me", "geheim ü", Ct));
        for (var i = 0; i < LoginGuard.MaxFailures; i++)
            Assert.Equal(LoginResult.Wrong, await guard.CheckAsync(source, i == 0 ? "you" : "me", "no", Ct));
        Assert.Equal(LoginResult.Blocked, await guard.CheckAsync(source, "me", "geheim ü", Ct));
        Assert.Equal(LoginResult.Ok, await guard.CheckAsync(IPAddress.Parse("192.168.1.3"), "me", "geheim ü", Ct));
    }

    [Fact]
    public async Task What_is_added_or_deleted_is_shown_at_once()
    {
        var library = new FolderLibrary(new() { Folders = { _folder.Root } });
        await library.ScanAsync(Ct);
        var files = new FileStore([_folder.Root], library.Refresh, NullLogger.Instance);
        IFileLibrary disk = library;
        async Task<List<string>> Titles() => [.. (await library.SearchAsync("folders",
            SearchCriteria.Parse("upnp:class derivedfrom \"object.item\""), 0, 100, [], Ct)).Objects.Select(o => o.Title)];

        // A folder that was not there is one now.
        Assert.Equal(FileResult.Ok, files.CreateFolder(_folder.Root, "new"));
        Assert.Equal(FileResult.Ok,
            await files.SaveAsync(Path.Combine(_folder.Root, "new"), "b.wav", Content, null, Ct));
        Assert.Equal(["b", "a"], (await Titles()).OrderByDescending(t => t));

        var b = (await library.SearchAsync("folders", SearchCriteria.Parse("dc:title = \"b\""), 0, 1, [], Ct))
            .Objects.Single();
        Assert.Equal(FileResult.Ok, files.Delete(disk.FilePath(b.Id)!));
        Assert.Equal(["a"], await Titles());
        // The folder has nothing to show any more.
        Assert.Empty((await library.SearchAsync("folders", SearchCriteria.Parse("dc:title = \"new\""), 0, 1, [], Ct))
            .Objects);
    }

    [Fact]
    public async Task The_web_calls_want_a_token_and_delete_only_files_of_folders()
    {
        var library = new FolderLibrary(new() { Folders = { _folder.Root } });
        await library.ScanAsync(Ct);
        var web = new WebFiles(library, new([_folder.Root], library.Refresh, NullLogger.Instance),
            new("me", PasswordHash.Create("secret"), NullLogger.Instance));
        async Task<WebReply?> Call(string method, string path, string? token = null, string body = "",
            params (string, string)[] query)
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            return await web.HandleAsync(new(method, path, query.ToDictionary(q => q.Item1, q => q.Item2),
                IPAddress.Loopback, token, bytes.Length, _ => new MemoryStream(bytes)), Ct);
        }
        var folder = (await library.SearchAsync("folders", SearchCriteria.Parse("dc:title = \"sub\""), 0, 1, [], Ct))
            .Objects.Single();

        Assert.Equal(401, (await Call("PUT", "api/file", null, "x", ("folder", folder.Id), ("name", "c.wav")))!.Status);
        Assert.Equal(401, (await Call("PUT", "api/login", body: """{"user":"me","password":"no"}"""))!.Status);
        Assert.Equal(400, (await Call("PUT", "api/login", body: "[]"))!.Status);
        var login = (await Call("PUT", "api/login", body: """{"user":"me","password":"secret"}"""))!;
        var token = System.Text.Json.JsonDocument.Parse(login.Body).RootElement.GetProperty("token").GetString();

        Assert.Equal(201, (await Call("PUT", "api/file", token, "x", ("folder", folder.Id), ("name", "c.wav")))!.Status);
        var artistsView = (await library.SearchAsync("folders", SearchCriteria.Parse("dc:title = \"c\""), 0, 1, [], Ct))
            .Objects.Single();
        Assert.Equal(404, (await Call("DELETE", "api/file", token, query: ("id", folder.Id)))!.Status);
        Assert.Equal(204, (await Call("DELETE", "api/file", token, query: ("id", artistsView.Id)))!.Status);
        Assert.Null(await Call("POST", "api/file", token));
    }

    [Fact]
    public async Task Ftp_with_tls_protects_commands_and_data_and_stops_guessing()
    {
        using var certificate = FtpCertificate.LoadOrCreate(Path.Combine(_folder.Outside, "state"), NullLogger.Instance);
        await using var server = new FtpServer(_files, new("me", PasswordHash.Create("secret"), NullLogger.Instance),
            certificate, false, () => [], NullLogger.Instance);
        server.Start(0);
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, server.Port, Ct);
        Stream control = client.GetStream();
        var reader = new StreamReader(control, Encoding.UTF8, false, 1024, leaveOpen: true);
        async Task<string> Send(string line)
        {
            await control.WriteAsync(Encoding.UTF8.GetBytes(line + "\r\n"), Ct);
            return (await reader.ReadLineAsync(Ct))!;
        }
        await reader.ReadLineAsync(Ct);
        Assert.StartsWith("234", await Send("AUTH TLS"));
        control = await Secured(control);
        reader = new StreamReader(control, Encoding.UTF8, false, 1024, leaveOpen: true);

        Assert.StartsWith("200", await Send("PBSZ 0"));
        Assert.StartsWith("534", await Send("PROT C"));
        Assert.StartsWith("331", await Send("USER me"));
        Assert.StartsWith("230", await Send("PASS secret"));

        // Data in the clear is refused until it is asked to be protected.
        Assert.StartsWith("229", await Send("EPSV"));
        Assert.StartsWith("521", await Send("LIST"));
        Assert.StartsWith("200", await Send("PROT P"));

        Assert.StartsWith("257", await Send("MKD /root/new"));
        Assert.StartsWith("226", await Transfer("STOR /root/new/b.m3u", "a.wav\n", null));
        var got = new StringBuilder();
        Assert.StartsWith("226", await Transfer("RETR /root/new/b.m3u", "", got));
        Assert.Equal("a.wav\n", got.ToString());
        got.Clear();
        Assert.StartsWith("226", await Transfer("MLSD /root/new", "", got));
        Assert.Contains("type=file;size=6;", got.ToString(), StringComparison.Ordinal);
        Assert.Equal("213 6", await Send("SIZE /root/new/b.m3u"));
        Assert.StartsWith("213 ", await Send("MDTM /root/new/b.m3u"));
        Assert.StartsWith("550", await Send("RMD /root/new"));
        Assert.StartsWith("250", await Send("DELE /root/new/b.m3u"));
        Assert.StartsWith("250", await Send("RMD /root/new"));
        Assert.StartsWith("425", await Send("RETR /root/sub/a.wav"));

        for (var i = 0; i < LoginGuard.MaxFailures; i++)
        {
            await Send("USER me");
            Assert.StartsWith("530", await Send("PASS wrong"));
        }
        await Send("USER me");
        Assert.StartsWith("421", await Send("PASS secret"));

        async Task<Stream> Secured(Stream plain)
        {
            var tls = new SslStream(plain, false, (_, shown, _, _) => shown?.GetCertHashString()
                == certificate.GetCertHashString());
            await tls.AuthenticateAsClientAsync("localhost");
            return tls;
        }

        async Task<string> Transfer(string command, string send, StringBuilder? received)
        {
            var passive = await Send("EPSV");
            var port = int.Parse(passive.Split('|')[3], System.Globalization.CultureInfo.InvariantCulture);
            using var data = new TcpClient();
            await data.ConnectAsync(IPAddress.Loopback, port, Ct);
            Assert.StartsWith("150", await Send(command));
            await using var secured = await Secured(data.GetStream());
            if (received is null)
            {
                await secured.WriteAsync(Encoding.UTF8.GetBytes(send), Ct);
                await ((SslStream)secured).ShutdownAsync();
            }
            else received.Append(await new StreamReader(secured).ReadToEndAsync(Ct));
            return (await reader.ReadLineAsync(Ct))!;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Ftp_takes_a_login_and_stays_inside_the_shares(bool plain)
    {
        using var certificate = FtpCertificate.LoadOrCreate(Path.Combine(_folder.Outside, "state"), NullLogger.Instance);
        await using var server = new FtpServer(_files, new("me", PasswordHash.Create("secret"), NullLogger.Instance),
            certificate, plain, () => [], NullLogger.Instance);
        server.Start(0);
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, server.Port, Ct);
        using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
        async Task<string> Send(string line)
        {
            await client.GetStream().WriteAsync(Encoding.UTF8.GetBytes(line + "\r\n"), Ct);
            return (await reader.ReadLineAsync(Ct))!;
        }
        await reader.ReadLineAsync(Ct);

        if (!plain)
        {
            Assert.StartsWith("530", await Send("USER me"));
            Assert.StartsWith("530", await Send("LIST"));
            return;
        }
        Assert.StartsWith("530", await Send("DELE /root/sub/a.wav"));
        Assert.StartsWith("331", await Send("USER me"));
        Assert.StartsWith("230", await Send("PASS secret"));
        Assert.StartsWith("250", await Send("CWD /root/sub"));
        Assert.StartsWith("250", await Send("CWD ../../../.."));
        Assert.Equal("257 \"/\"", await Send("PWD"));
        Assert.StartsWith("550", await Send("DELE ../outside/secret.wav"));
        Assert.StartsWith("550", await Send("RMD /root"));
        Assert.StartsWith("502", await Send("PORT 127,0,0,1,0,21"));

        async Task<(string Data, string End)> Transfer(string command, string send = "")
        {
            var passive = await Send("EPSV");
            var port = int.Parse(passive.Split('|')[3], System.Globalization.CultureInfo.InvariantCulture);
            using var data = new TcpClient();
            await data.ConnectAsync(IPAddress.Loopback, port, Ct);
            Assert.StartsWith("150", await Send(command));
            if (send.Length > 0)
            {
                await data.GetStream().WriteAsync(Encoding.UTF8.GetBytes(send), Ct);
                data.Client.Shutdown(SocketShutdown.Send);
            }
            var text = send.Length > 0 ? "" : await new StreamReader(data.GetStream()).ReadToEndAsync(Ct);
            return (text, (await reader.ReadLineAsync(Ct))!);
        }
        Assert.Contains(" root", (await Transfer("LIST")).Data, StringComparison.Ordinal);
        Assert.StartsWith("226", (await Transfer("STOR /root/b.m3u", "a.wav\n")).End);
        Assert.StartsWith("553", (await Transfer("STOR /root/b.exe", "x")).End);
        Assert.Equal("a.wav\n", (await Transfer("RETR /root/b.m3u")).Data);
        Assert.StartsWith("250", await Send("DELE /root/b.m3u"));
        Assert.False(File.Exists(Path.Combine(_folder.Root, "b.m3u")));
    }
}
