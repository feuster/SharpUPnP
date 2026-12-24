using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Upnp.Core;

namespace Upnp.Hosting;

/// <summary>One subscriber with its ordered send queue.</summary>
/// <param name="sid">Subscription id.</param>
/// <param name="serviceKey">The subscribed service.</param>
/// <param name="service">The subscribed service.</param>
/// <param name="source">The subscriber's address, with its zone when link-local.</param>
/// <param name="local">The address the subscription arrived on; events leave from it.</param>
/// <param name="callbacks">Tried in order for each event.</param>
/// <param name="sendTimeout">For one event, shared among the callbacks.</param>
/// <param name="logger">For failed deliveries.</param>
internal sealed class Subscription(string sid, int serviceKey, IUpnpService service, IPAddress source,
    IPAddress local, IReadOnlyList<Uri> callbacks, TimeSpan sendTimeout, ILogger logger)
{
    private readonly Channel<(uint Sequence, byte[] Body)> _queue =
        Channel.CreateBounded<(uint, byte[])>(new BoundedChannelOptions(100)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
        });
    private readonly CancellationTokenSource _cancelled = new();
    private int _started;
    private uint _sequence;

    public string Sid => sid;
    public int ServiceKey => serviceKey;
    public IUpnpService Service => service;
    public IPAddress Source => source;
    public IPAddress Local => local;
    /// <summary>A timestamp of the clock the subscriptions use.</summary>
    public long Expires { get; set; }

    /// <summary>The number is taken here, so a dropped event shows as a gap. Not thread-safe.</summary>
    public void Queue(byte[] body)
    {
        _sequence = Subscriptions.Next(_sequence);
        _queue.Writer.TryWrite((_sequence, body));
    }

    public void Cancel() => _cancelled.Cancel();

    public async Task RunAsync(Func<IReadOnlyList<KeyValuePair<string, string>>> state, Func<bool> alive,
        Action end)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) return;
        var ct = _cancelled.Token;
        try
        {
            using var client = CreateClient();
            byte[] initial;
            try
            {
                initial = GenaPropertySetSerializer.Write(state());
            }
            catch (Exception e)
            {
                // An empty first event would pass for the state. Ended, the subscriber subscribes anew.
                logger.LogWarning(e, "The state for {Source} cannot be read", source);
                UpnpDiagnostics.Report(e);
                end();
                return;
            }
            ct.ThrowIfCancellationRequested();
            await SendAsync(client, 0, initial, ct).ConfigureAwait(false);
            await foreach (var (sequence, body) in _queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                // Nothing else may call in for a long time, so expiry is checked here too.
                if (!alive()) break;
                await SendAsync(client, sequence, body, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Eventing to {Source} stopped", source);
            UpnpDiagnostics.Report(e);
        }
    }

    private HttpClient CreateClient() => new(new SocketsHttpHandler
    {
        // A redirect could point anywhere, past the check of the callback address.
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        MaxResponseDrainSize = 0,
        ConnectCallback = async (context, ct) =>
        {
            var socket = new Socket(source.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                socket.Bind(new IPEndPoint(local, 0));
                await socket.ConnectAsync(new IPEndPoint(source, context.DnsEndPoint.Port), ct)
                    .ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    })
    { Timeout = Timeout.InfiniteTimeSpan };

    // A failed delivery keeps the subscription; the subscriber notices the gap in the sequence.
    private async Task SendAsync(HttpClient client, uint sequence, byte[] body, CancellationToken ct)
    {
        foreach (var callback in callbacks)
        {
            // Each has its share, so that a hanging one leaves time for the next.
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(sendTimeout / callbacks.Count);
            using var request = new HttpRequestMessage(new HttpMethod("NOTIFY"), callback)
            {
                Content = new ByteArrayContent(body),
            };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("text/xml") { CharSet = "\"utf-8\"" };
            request.Headers.TryAddWithoutValidation("NT", "upnp:event");
            request.Headers.TryAddWithoutValidation("NTS", "upnp:propchange");
            request.Headers.TryAddWithoutValidation("SID", sid);
            request.Headers.TryAddWithoutValidation("SEQ", sequence.ToString(CultureInfo.InvariantCulture));
            try
            {
                using var response = await client
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    logger.LogDebug("GENA NOTIFY {Sequence} to {Callback}", sequence, callback);
                    return;
                }
                logger.LogDebug("NOTIFY to {Callback} answered {Status}", callback, (int)response.StatusCode);
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException
                && !ct.IsCancellationRequested)
            {
                logger.LogDebug(e, "NOTIFY to {Callback} failed", callback);
            }
        }
    }
}
