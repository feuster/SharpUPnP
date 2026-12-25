using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Upnp.Server;

// One control connection (RFC 959, 2228, 2428, 3659, 4217). Everything that changes files goes through FileStore.
internal sealed class FtpSession(FileStore files, LoginGuard guard, X509Certificate2 certificate, bool plain,
    Socket socket, IPAddress local, IPAddress remote, ILogger logger) : IAsyncDisposable
{
    private const int MaxLine = 4096;
    private static readonly TimeSpan LoginLimit = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan DataLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StallLimit = TimeSpan.FromMinutes(1);

    private readonly byte[] _buffer = new byte[MaxLine];
    private Stream _control = new NetworkStream(socket, ownsSocket: false);
    private TcpListener? _passive;
    private int _buffered;
    private bool _secure, _protected, _loggedIn;
    private string _directory = "/", _name = "";
    private readonly long _connected = Environment.TickCount64;

    public async ValueTask DisposeAsync()
    {
        _passive?.Stop();
        await _control.DisposeAsync().ConfigureAwait(false);
    }

    public async Task RunAsync(CancellationToken ct)
    {
        await ReplyAsync("220 SharpUPnP", ct).ConfigureAwait(false);
        while (await ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            var space = line.IndexOf(' ');
            var command = (space < 0 ? line : line[..space]).ToUpperInvariant();
            var argument = space < 0 ? "" : line[(space + 1)..];
            if (command == "QUIT")
            {
                await ReplyAsync("221 Bye", ct).ConfigureAwait(false);
                return;
            }
            // Nobody stays forever without logging in.
            if (!_loggedIn && Environment.TickCount64 - _connected > LoginLimit.TotalMilliseconds) return;
            if (argument.Any(char.IsControl))
                await ReplyAsync("501 Control characters are not allowed", ct).ConfigureAwait(false);
            else if (!await HandleAsync(command, argument, ct).ConfigureAwait(false)) return;
        }
    }

    private async Task<string?> ReadLineAsync(CancellationToken ct)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        idle.CancelAfter(_loggedIn ? IdleLimit : LoginLimit);
        while (true)
        {
            var end = Array.IndexOf(_buffer, (byte)'\n', 0, _buffered);
            if (end >= 0)
            {
                var line = Encoding.UTF8.GetString(_buffer, 0, end).TrimEnd('\r');
                _buffer.AsSpan(end + 1, _buffered - end - 1).CopyTo(_buffer);
                _buffered -= end + 1;
                return line;
            }
            if (_buffered == _buffer.Length) return null;
            var read = await _control.ReadAsync(_buffer.AsMemory(_buffered), idle.Token).ConfigureAwait(false);
            if (read == 0) return null;
            _buffered += read;
        }
    }

    private ValueTask ReplyAsync(string reply, CancellationToken ct) =>
        _control.WriteAsync(Encoding.UTF8.GetBytes(reply + "\r\n"), ct);

    // False to end the connection.
    private async Task<bool> HandleAsync(string command, string argument, CancellationToken ct)
    {
        switch (command)
        {
            case "AUTH" when !_secure && argument.ToUpperInvariant() is "TLS" or "SSL":
                await ReplyAsync("234 Go on", ct).ConfigureAwait(false);
                // What was sent before TLS began is not taken for part of it.
                _buffered = 0;
                var tls = new SslStream(_control);
                _control = tls;
                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    limit.CancelAfter(DataLimit);
                    await tls.AuthenticateAsServerAsync(Server(), limit.Token).ConfigureAwait(false);
                }
                (_secure, _loggedIn, _name) = (true, false, "");
                return true;
            case "FEAT":
                await ReplyAsync("211-Features:\r\n AUTH TLS\r\n PBSZ\r\n PROT\r\n EPSV\r\n PASV\r\n SIZE\r\n MDTM\r\n "
                    + "MLST type*;size*;modify*;\r\n UTF8\r\n211 End", ct).ConfigureAwait(false);
                return true;
            case "PBSZ" when _secure:
                await ReplyAsync("200 PBSZ=0", ct).ConfigureAwait(false);
                return true;
            case "PROT" when _secure:
                var level = argument.ToUpperInvariant();
                if (level is "P" or "C" && (level == "P" || plain))
                {
                    _protected = level == "P";
                    await ReplyAsync("200 OK", ct).ConfigureAwait(false);
                }
                else await ReplyAsync("534 Only protected data", ct).ConfigureAwait(false);
                return true;
            case "USER":
                if (!_secure && !plain) await ReplyAsync("530 Use TLS first (AUTH TLS)", ct).ConfigureAwait(false);
                else
                {
                    (_name, _loggedIn) = (argument, false);
                    await ReplyAsync("331 Password", ct).ConfigureAwait(false);
                }
                return true;
            case "PASS" when _name.Length > 0 && (_secure || plain):
                var result = await guard.CheckAsync(remote, _name, argument, ct).ConfigureAwait(false);
                _loggedIn = result == LoginResult.Ok;
                await ReplyAsync(result switch
                {
                    LoginResult.Ok => "230 Logged in",
                    LoginResult.Blocked => "421 Too many attempts, try again later",
                    _ => "530 Wrong user or password",
                }, ct).ConfigureAwait(false);
                return result != LoginResult.Blocked;
            case "NOOP":
                await ReplyAsync("200 OK", ct).ConfigureAwait(false);
                return true;
        }
        if (!_loggedIn)
        {
            await ReplyAsync("530 Not logged in", ct).ConfigureAwait(false);
            return true;
        }
        await FileCommandAsync(command, argument, ct).ConfigureAwait(false);
        return true;
    }

    private SslServerAuthenticationOptions Server() => new() { ServerCertificate = certificate };

    private async Task FileCommandAsync(string command, string argument, CancellationToken ct)
    {
        // "LIST -la" asks for a form of the list, not for a file.
        if (command is "LIST" or "NLST")
            while (argument.StartsWith('-'))
                argument = argument.IndexOf(' ') is var at and >= 0 ? argument[(at + 1)..] : "";
        var path = FileStore.Normalize(_directory, argument);
        switch (command)
        {
            case "SYST":
                await ReplyAsync("215 UNIX Type: L8", ct).ConfigureAwait(false);
                break;
            case "OPTS" when argument.StartsWith("UTF8", StringComparison.OrdinalIgnoreCase):
            case "TYPE":
            case "MODE" when argument.Equals("S", StringComparison.OrdinalIgnoreCase):
            case "STRU" when argument.Equals("F", StringComparison.OrdinalIgnoreCase):
                await ReplyAsync("200 OK", ct).ConfigureAwait(false);
                break;
            case "PWD" or "XPWD":
                await ReplyAsync($"257 \"{_directory.Replace("\"", "\"\"")}\"", ct).ConfigureAwait(false);
                break;
            case "CWD" or "XCWD" or "CDUP" or "XCUP":
                if (command is "CDUP" or "XCUP") path = FileStore.Normalize(_directory, "..");
                if (path == "/" || files.Find(path) is DirectoryInfo)
                {
                    _directory = path;
                    await ReplyAsync("250 OK", ct).ConfigureAwait(false);
                }
                else await ReplyAsync("550 There is no such folder", ct).ConfigureAwait(false);
                break;
            case "PASV" or "EPSV":
                await ListenAsync(command == "EPSV", ct).ConfigureAwait(false);
                break;
            case "PORT" or "EPRT":
                // The server connects to nobody: it could be sent to attack a third party.
                await ReplyAsync("502 Passive mode only", ct).ConfigureAwait(false);
                break;
            case "LIST" or "NLST" or "MLSD":
                await ListAsync(command, path, ct).ConfigureAwait(false);
                break;
            case "MLST":
                if (Entry(path) is { } one)
                    await ReplyAsync($"250-Listing\r\n {Facts(one.Entry)} {path}\r\n250 End", ct).ConfigureAwait(false);
                else if (path == "/")
                    await ReplyAsync("250-Listing\r\n type=dir; /\r\n250 End", ct).ConfigureAwait(false);
                else await ReplyAsync("550 There is no such file", ct).ConfigureAwait(false);
                break;
            case "SIZE" or "MDTM":
                if (files.Find(path) is FileInfo file)
                    await ReplyAsync("213 " + (command == "SIZE" ? file.Length.ToString(CultureInfo.InvariantCulture)
                        : Time(file)), ct).ConfigureAwait(false);
                else await ReplyAsync("550 There is no such file", ct).ConfigureAwait(false);
                break;
            case "RETR":
                await SendAsync(path, ct).ConfigureAwait(false);
                break;
            case "STOR":
                await ReceiveAsync(path, ct).ConfigureAwait(false);
                break;
            case "DELE":
                await ResultAsync(files.Find(path) is FileInfo old ? files.Delete(old.FullName) : FileResult.NotFound,
                    "250 Deleted", ct).ConfigureAwait(false);
                break;
            case "MKD" or "XMKD":
                await ResultAsync(Parent(path) is { } parent ? files.CreateFolder(parent, Name(path))
                    : FileResult.Denied, $"257 \"{path.Replace("\"", "\"\"")}\"", ct).ConfigureAwait(false);
                break;
            case "RMD" or "XRMD":
                await ResultAsync(files.Find(path) is DirectoryInfo folder ? files.RemoveFolder(folder.FullName)
                    : FileResult.NotFound, "250 Removed", ct).ConfigureAwait(false);
                break;
            case "ABOR":
                await ReplyAsync("226 OK", ct).ConfigureAwait(false);
                break;
            default:
                await ReplyAsync("502 Not supported", ct).ConfigureAwait(false);
                break;
        }
    }

    private static string Name(string path) => path[(path.LastIndexOf('/') + 1)..];

    // The folder of the disk a new entry would be made in; null at the root, where only the shares are.
    private string? Parent(string path) =>
        files.Find(path[..Math.Max(path.LastIndexOf('/'), 0)]) is DirectoryInfo folder ? folder.FullName : null;

    private (FileSystemInfo Entry, string Name)? Entry(string path) =>
        files.Find(path) is { } found ? (found, Name(path)) : null;

    private Task ResultAsync(FileResult result, string ok, CancellationToken ct) => ReplyAsync(result switch
    {
        FileResult.Ok => ok,
        FileResult.Exists => "550 There is a file or folder of that name",
        FileResult.BadName => "553 That name is not allowed",
        FileResult.BadType => "553 Only media files and playlists are taken",
        FileResult.NoSpace => "452 Not enough space",
        FileResult.Busy => "450 Too many uploads at once",
        FileResult.NotEmpty => "550 The folder is not empty",
        FileResult.Incomplete => "451 The file is not complete",
        FileResult.NotFound => "550 There is no such file or folder",
        _ => "550 Not allowed",
    }, ct).AsTask();

    private async Task ListenAsync(bool extended, CancellationToken ct)
    {
        _passive?.Stop();
        if (!extended && local.AddressFamily != AddressFamily.InterNetwork)
        {
            await ReplyAsync("522 Use EPSV", ct).ConfigureAwait(false);
            return;
        }
        _passive = new TcpListener(local, 0);
        _passive.Start(1);
        var port = ((IPEndPoint)_passive.LocalEndpoint).Port;
        await ReplyAsync(extended
            ? $"229 Entering Extended Passive Mode (|||{port}|)"
            : $"227 Entering Passive Mode ({local.ToString().Replace('.', ',')},{port >> 8},{port & 255})", ct)
            .ConfigureAwait(false);
    }

    // The data connection, from the address of the control connection only.
    private async Task TransferAsync(Func<Stream, CancellationToken, Task<FileResult>> transfer, CancellationToken ct)
    {
        if (_passive is not { } listener)
        {
            await ReplyAsync("425 Use PASV first", ct).ConfigureAwait(false);
            return;
        }
        _passive = null;
        if (!plain && !_protected)
        {
            listener.Stop();
            await ReplyAsync("521 Data must be protected (PROT P)", ct).ConfigureAwait(false);
            return;
        }
        await ReplyAsync("150 Go on", ct).ConfigureAwait(false);
        var result = FileResult.Incomplete;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(DataLimit);
            Socket data;
            while (true)
            {
                data = await listener.AcceptSocketAsync(limit.Token).ConfigureAwait(false);
                if (FtpServer.Plain(((IPEndPoint)data.RemoteEndPoint!).Address).Equals(remote)) break;
                logger.LogWarning("A data connection from a foreign address was refused");
                data.Dispose();
            }
            Stream stream = new NetworkStream(data, ownsSocket: true);
            await using (stream.ConfigureAwait(false))
            {
                if (_protected)
                {
                    var tls = new SslStream(stream);
                    stream = tls;
                    await tls.AuthenticateAsServerAsync(Server(), limit.Token).ConfigureAwait(false);
                }
                result = await transfer(stream, ct).ConfigureAwait(false);
                // Without this the other side cannot tell the end from a cut.
                if (stream is SslStream secured) await secured.ShutdownAsync().ConfigureAwait(false);
                await stream.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is IOException or SocketException
            or OperationCanceledException or System.Security.Authentication.AuthenticationException)
        {
            logger.LogDebug(e, "A transfer failed");
            await ReplyAsync("426 The transfer failed", ct).ConfigureAwait(false);
            return;
        }
        finally
        {
            listener.Stop();
        }
        await ResultAsync(result, "226 Done", ct).ConfigureAwait(false);
    }

    private static string Time(FileSystemInfo entry) =>
        entry.LastWriteTimeUtc.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);

    private static string Facts(FileSystemInfo entry) => entry is FileInfo file
        ? $"type=file;size={file.Length};modify={Time(entry)};"
        : $"type=dir;modify={Time(entry)};";

    private async Task ListAsync(string command, string path, CancellationToken ct)
    {
        List<(FileSystemInfo Entry, string Name)> entries;
        if (path == "/")
            entries = [.. files.Shares.Where(s => Directory.Exists(s.Value))
                .Select(s => ((FileSystemInfo)new DirectoryInfo(s.Value), s.Key))];
        else if (files.Find(path) is DirectoryInfo folder)
            entries = [.. files.List(folder).Select(e => (e, e.Name))];
        else if (files.Find(path) is { } single)
            entries = [(single, Name(path))];
        else
        {
            await ReplyAsync("550 There is no such folder", ct).ConfigureAwait(false);
            return;
        }

        var text = new StringBuilder();
        foreach (var (entry, name) in entries)
        {
            var folder = entry is DirectoryInfo;
            var when = entry.LastWriteTime;
            text.Append(command switch
            {
                "NLST" => name,
                "MLSD" => $"{Facts(entry)} {name}",
                _ => string.Create(CultureInfo.InvariantCulture,
                    $"{(folder ? "drwxr-xr-x" : "-rw-r--r--")} 1 ftp ftp {(entry is FileInfo f ? f.Length : 0),14} ")
                    + when.ToString(when > DateTime.Now.AddMonths(-6) && when <= DateTime.Now ? "MMM dd HH:mm"
                        : "MMM dd  yyyy", CultureInfo.InvariantCulture) + " " + name,
            }).Append("\r\n");
        }
        await TransferAsync(async (data, token) =>
        {
            await data.WriteAsync(Encoding.UTF8.GetBytes(text.ToString()), token).ConfigureAwait(false);
            return FileResult.Ok;
        }, ct).ConfigureAwait(false);
    }

    private async Task SendAsync(string path, CancellationToken ct)
    {
        if (files.Find(path) is not FileInfo file)
        {
            await ReplyAsync("550 There is no such file", ct).ConfigureAwait(false);
            return;
        }
        FileStream content;
        try
        {
            content = new(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                128 * 1024, useAsync: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await ReplyAsync("550 The file cannot be opened", ct).ConfigureAwait(false);
            return;
        }
        await using (content.ConfigureAwait(false))
            await TransferAsync(async (data, token) =>
            {
                await new StalledStream(data, StallLimit).CopyFromAsync(content, token).ConfigureAwait(false);
                return FileResult.Ok;
            }, ct).ConfigureAwait(false);
    }

    private async Task ReceiveAsync(string path, CancellationToken ct)
    {
        if (Parent(path) is not { } folder)
        {
            await ReplyAsync("550 There is no such folder", ct).ConfigureAwait(false);
            return;
        }
        await TransferAsync((data, token) =>
            files.SaveAsync(folder, Name(path), new StalledStream(data, StallLimit), null, token), ct)
            .ConfigureAwait(false);
    }

    // A transfer that stands still ends: it holds one of the few places.
    private sealed class StalledStream(Stream inner, TimeSpan limit) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
            stall.CancelAfter(limit);
            return await inner.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
        }

        public async Task CopyFromAsync(Stream content, CancellationToken ct)
        {
            var buffer = new byte[128 * 1024];
            int read;
            while ((read = await content.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
                stall.CancelAfter(limit);
                await inner.WriteAsync(buffer.AsMemory(0, read), stall.Token).ConfigureAwait(false);
            }
        }
    }
}
