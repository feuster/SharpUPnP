using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Upnp.Core;

namespace Upnp.App.MediaPlayer;

/// <summary>
/// Stands between LibVLC and an HLS stream. LibVLC would open whatever address a manifest names, local files and
/// shares included. Here every address is replaced by one on 127.0.0.1, and only http and https are fetched.
/// </summary>
internal sealed partial class HlsRelay : IAsyncDisposable
{
    private const int MaxManifest = 4 * 1024 * 1024;
    // A live stream names new pieces for ever; the oldest are forgotten.
    private const int MaxAddresses = 20_000;
    private static readonly TimeSpan Answer = TimeSpan.FromSeconds(20);
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        UseProxy = false,
        UseCookies = false,
        MaxAutomaticRedirections = 5,
    })
    { Timeout = Timeout.InfiniteTimeSpan };

    private readonly Lock _lock = new();
    private readonly Dictionary<string, int> _numbers = new(StringComparer.Ordinal);
    private readonly Dictionary<int, Uri> _addresses = [];
    private readonly string _token = Guid.NewGuid().ToString("N");
    private WebApplication? _server;
    private string _base = "";
    private int _next;

    /// <summary>What LibVLC opens.</summary>
    public Uri Address { get; private set; } = null!;

    /// <summary>Starts a relay for the stream; fails when it does not answer with a manifest.</summary>
    public static async Task<HlsRelay> OpenAsync(Uri stream, CancellationToken ct)
    {
        var relay = new HlsRelay();
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Answer);
            using (var first = await Client.GetAsync(stream, HttpCompletionOption.ResponseHeadersRead, limit.Token)
                .ConfigureAwait(false))
            {
                first.EnsureSuccessStatusCode();
                var head = new byte[10];
                await using var body = await first.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
                var read = await body.ReadAtLeastAsync(head, head.Length, false, limit.Token).ConfigureAwait(false);
                if (!IsManifest(head.AsSpan(0, read))) throw new IOException("This is not a stream that can be played.");
            }
            await relay.ListenAsync(limit.Token).ConfigureAwait(false);
            relay.Address = relay.Local(stream);
            return relay;
        }
        catch (Exception e)
        {
            await relay.DisposeAsync().ConfigureAwait(false);
            if (ct.IsCancellationRequested) throw;
            throw new IOException("The stream cannot be fetched.", e);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_server is null) return;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        await _server.StopAsync(limit.Token).ConfigureAwait(false);
        await _server.DisposeAsync().ConfigureAwait(false);
    }

    private async Task ListenAsync(CancellationToken ct)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
        _server = builder.Build();
        _server.Run(ServeAsync);
        await _server.StartAsync(ct).ConfigureAwait(false);
        _base = $"{_server.Urls.Single()}/{_token}/";
    }

    private Uri Local(Uri remote)
    {
        lock (_lock)
        {
            if (!_numbers.TryGetValue(remote.AbsoluteUri, out var number))
            {
                number = ++_next;
                _numbers[remote.AbsoluteUri] = number;
                _addresses[number] = remote;
                if (_addresses.Remove(number - MaxAddresses, out var old)) _numbers.Remove(old.AbsoluteUri);
            }
            // LibVLC tells some formats by the name's end.
            var end = Path.GetExtension(remote.AbsolutePath);
            return new($"{_base}{number}{(Extension().IsMatch(end) ? end : "")}");
        }
    }

    private async Task ServeAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? "";
        Uri? remote = null;
        if (path.StartsWith($"/{_token}/", StringComparison.Ordinal)
            && int.TryParse(Path.GetFileNameWithoutExtension(path), out var number))
            lock (_lock) _addresses.TryGetValue(number, out remote);
        if (remote is null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        try
        {
            await RelayAsync(context, remote).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            if (!context.RequestAborted.IsCancellationRequested) UpnpDiagnostics.Report(e);
            if (!context.Response.HasStarted) context.Response.StatusCode = StatusCodes.Status502BadGateway;
            else context.Abort();
        }
    }

    private async Task RelayAsync(HttpContext context, Uri remote)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        limit.CancelAfter(Answer);
        using var request = new HttpRequestMessage(HttpMethod.Get, remote);
        if (RangeHeaderValue.TryParse(context.Request.Headers.Range.ToString(), out var range))
            request.Headers.Range = range;
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token)
            .ConfigureAwait(false);
        context.Response.StatusCode = (int)response.StatusCode;
        if (!response.IsSuccessStatusCode) return;

        await using var body = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        var head = new byte[10];
        var read = await body.ReadAtLeastAsync(head, head.Length, false, limit.Token).ConfigureAwait(false);
        // Another kind of manifest (DASH) would name addresses of its own.
        // Not every '<': a key or an encrypted piece may start with that byte.
        if (head.AsSpan(0, read).StartsWith("<?xml"u8) || head.AsSpan(0, read).StartsWith("<MPD"u8))
            throw new IOException("The stream sent markup.");

        if (IsManifest(head.AsSpan(0, read)))
        {
            var text = new MemoryStream();
            text.Write(head, 0, read);
            var buffer = new byte[64 * 1024];
            int more;
            while ((more = await body.ReadAsync(buffer, limit.Token).ConfigureAwait(false)) > 0)
            {
                if (text.Length + more > MaxManifest) throw new IOException("The manifest is too long.");
                text.Write(buffer, 0, more);
            }
            // Relative addresses count from where the redirects ended.
            var rewritten = Rewrite(Encoding.UTF8.GetString(text.ToArray()),
                response.RequestMessage!.RequestUri!, Local);
            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "application/vnd.apple.mpegurl";
            await context.Response.WriteAsync(rewritten, context.RequestAborted).ConfigureAwait(false);
            return;
        }

        context.Response.ContentLength = response.Content.Headers.ContentLength;
        if (response.Content.Headers.ContentRange is { } part)
            context.Response.Headers.ContentRange = part.ToString();
        await context.Response.Body.WriteAsync(head.AsMemory(0, read), context.RequestAborted).ConfigureAwait(false);
        var chunk = new byte[64 * 1024];
        while (true)
        {
            // A server that vanishes leaves the connection open and silent.
            limit.CancelAfter(Answer);
            var count = await body.ReadAsync(chunk, limit.Token).ConfigureAwait(false);
            if (count == 0) break;
            await context.Response.Body.WriteAsync(chunk.AsMemory(0, count), limit.Token).ConfigureAwait(false);
        }
    }

    private static bool IsManifest(ReadOnlySpan<byte> head) =>
        head.StartsWith("#EXTM3U"u8) || head.StartsWith("\uFEFF#EXTM3U"u8);

    /// <summary>The manifest with every address passed through <paramref name="local"/>; what is not http or https
    /// is taken out.</summary>
    internal static string Rewrite(string manifest, Uri from, Func<Uri, Uri> local)
    {
        string Address(string named) =>
            Uri.TryCreate(from, named, out var uri) && uri.Scheme is "http" or "https" ? local(uri).AbsoluteUri : "";

        var result = new StringBuilder();
        foreach (var raw in manifest.TrimStart('\uFEFF').Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            result.Append(line[0] == '#'
                ? Attribute().Replace(line, m => $"URI=\"{Address(m.Groups[m.Groups[1].Success ? 1 : 2].Value)}\"")
                : Address(line)).Append('\n');
        }
        return result.ToString();
    }

    // A value in quotes may hold commas.
    [GeneratedRegex("""URI\s*=\s*(?:"([^"]*)"?|([^",]*))""", RegexOptions.IgnoreCase)]
    private static partial Regex Attribute();

    [GeneratedRegex(@"^\.[A-Za-z0-9]{1,5}$")]
    private static partial Regex Extension();
}
