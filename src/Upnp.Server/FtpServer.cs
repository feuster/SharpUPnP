using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;
using Upnp.Core;

namespace Upnp.Server;

/// <summary>An FTP server over the media folders: the local network only, passive transfers only, and TLS unless
/// plain logins were asked for.</summary>
internal sealed class FtpServer(FileStore files, LoginGuard guard, X509Certificate2 certificate, bool plain,
    Func<IReadOnlyList<LocalSubnet>> subnets, ILogger logger) : IAsyncDisposable
{
    private const int MaxSessions = 16;
    private const int MaxSessionsPerSource = 8;

    private readonly CancellationTokenSource _ending = new();
    private readonly Dictionary<IPAddress, int> _sources = [];
    private readonly List<Task> _sessions = [];
    private TcpListener? _listener;
    private Task _accepting = Task.CompletedTask;

    internal int Port { get; private set; }

    public void Start(int port)
    {
        // Every address: which of them serve is looked at for each connection, so that changes are followed.
        _listener = TcpListener.Create(port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _accepting = AcceptAsync(_listener, _ending.Token);
    }

    public async ValueTask DisposeAsync()
    {
        await _ending.CancelAsync().ConfigureAwait(false);
        _listener?.Stop();
        await _accepting.ConfigureAwait(false);
        Task[] running;
        lock (_sessions) running = [.. _sessions];
        await Task.WhenAll(running).ConfigureAwait(false);
        _ending.Dispose();
    }

    internal static IPAddress Plain(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    private bool Allowed(IPAddress local, IPAddress remote) =>
        IPAddress.IsLoopback(local) && IPAddress.IsLoopback(remote)
        || subnets().Any(s => s.Address.GetAddressBytes().AsSpan().SequenceEqual(local.GetAddressBytes())
            && s.Contains(remote));

    private async Task AcceptAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Socket socket;
            try
            {
                socket = await listener.AcceptSocketAsync(ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
            catch (SocketException e)
            {
                logger.LogDebug(e, "A connection was not accepted");
                await Task.Delay(100, CancellationToken.None).ConfigureAwait(false);
                continue;
            }
            if (socket.LocalEndPoint is not IPEndPoint local || socket.RemoteEndPoint is not IPEndPoint remote
                || !Allowed(Plain(local.Address), Plain(remote.Address)) || !Enter(Plain(remote.Address)))
            {
                socket.Dispose();
                continue;
            }
            var session = Task.Run(() => ServeAsync(socket, Plain(local.Address), Plain(remote.Address), ct), ct);
            lock (_sessions)
            {
                _sessions.RemoveAll(s => s.IsCompleted);
                _sessions.Add(session);
            }
        }
    }

    private bool Enter(IPAddress source)
    {
        lock (_sources)
        {
            var open = _sources.GetValueOrDefault(source);
            if (open >= MaxSessionsPerSource || _sources.Values.Sum() >= MaxSessions) return false;
            _sources[source] = open + 1;
            return true;
        }
    }

    private async Task ServeAsync(Socket socket, IPAddress local, IPAddress remote, CancellationToken ct)
    {
        try
        {
            var session = new FtpSession(files, guard, certificate, plain, socket, local, remote, logger);
            await using (session.ConfigureAwait(false))
                await session.RunAsync(ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException
            or System.Security.Authentication.AuthenticationException)
        {
            logger.LogDebug(e, "The FTP connection of {Address} ended", remote);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "The FTP connection of {Address} failed", remote);
            UpnpDiagnostics.Report(e);
        }
        finally
        {
            socket.Dispose();
            lock (_sources)
                if (--_sources[remote] == 0) _sources.Remove(remote);
        }
    }
}
