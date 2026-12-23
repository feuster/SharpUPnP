using System.Net;
using System.Net.Http.Headers;
using Upnp.Core;

namespace Upnp.Controller;

/// <summary>The only way the control point talks to a device: no redirects, no proxy, bounded and timed.</summary>
internal sealed class DeviceHttp : IDisposable
{
    private readonly HttpClient _client;
    private readonly TimeSpan _timeout;

    public DeviceHttp(TimeSpan timeout)
    {
        _timeout = timeout;
        _client = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    /// <summary>Sends a request and reads at most <paramref name="maxBytes"/> of the answer; 0 reads nothing.</summary>
    /// <exception cref="TimeoutException">No complete answer in time.</exception>
    public async Task<(HttpStatusCode Status, byte[] Body, HttpResponseHeaders Headers)> SendAsync(
        HttpRequestMessage request, int maxBytes, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_timeout);
        try
        {
            using var response = await _client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            if (maxBytes == 0) return (response.StatusCode, [], response.Headers);
            await using var content = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            var body = new MemoryStream();
            var buffer = new byte[16 * 1024];
            int read;
            while ((read = await content.ReadAsync(buffer, limit.Token).ConfigureAwait(false)) > 0)
            {
                if (body.Length + read > maxBytes)
                    throw UpnpDiagnostics.Report(new UpnpParseException($"{request.RequestUri} answers too much."));
                body.Write(buffer, 0, read);
            }
            return (response.StatusCode, body.ToArray(), response.Headers);
        }
        catch (IOException e)
        {
            // Cut off in the middle of the answer.
            throw UpnpDiagnostics.Report(new HttpRequestException($"{request.RequestUri} broke off.", e));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw UpnpDiagnostics.Report(new TimeoutException($"{request.RequestUri} does not answer."));
        }
    }

    public void Dispose() => _client.Dispose();
}
