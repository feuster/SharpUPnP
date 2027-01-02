using System.Globalization;
using Upnp.Core;

namespace Upnp.Server;

/// <summary>What a station says: its song, nothing this time, or that it never names one.</summary>
internal readonly record struct Song(string? Title, bool None = false);

/// <summary>
/// Asks stations for their song (ICY), for pages: a browser may not send the header that asks for it. Only the first
/// block is read, and what was heard is kept a while, so that many pages cost a station one request.
/// </summary>
internal sealed class StationSongs
{
    private const int MaxInterval = 1_000_000;
    private static readonly TimeSpan Kept = TimeSpan.FromSeconds(15);

    // Redirects stay within http and https: the handler follows nothing else.
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        UseProxy = false,
        UseCookies = false,
        MaxAutomaticRedirections = 5,
    })
    { Timeout = Timeout.InfiniteTimeSpan };

    private readonly Dictionary<Uri, (long At, Task<Song?> Song)> _heard = [];

    public TimeSpan Limit { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Null when the station could not be asked.</summary>
    public Task<Song?> AskAsync(Uri station, CancellationToken ct)
    {
        Task<Song?> song;
        lock (_heard)
        {
            if (_heard.TryGetValue(station, out var known)
                && (!known.Song.IsCompleted || Environment.TickCount64 - known.At < Kept.TotalMilliseconds))
                song = known.Song;
            else
            {
                if (_heard.Count >= 200) _heard.Clear();
                // Not with the asker's token: others wait for the same answer.
                song = Task.Run(() => ReadAsync(station), CancellationToken.None);
                _heard[station] = (Environment.TickCount64, song);
            }
        }
        return song.WaitAsync(ct);
    }

    private async Task<Song?> ReadAsync(Uri station)
    {
        try
        {
            using var limit = new CancellationTokenSource(Limit);
            using var request = new HttpRequestMessage(HttpMethod.Get, station);
            request.Headers.TryAddWithoutValidation("Icy-MetaData", "1");
            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            if (!response.Headers.TryGetValues("icy-metaint", out var values)
                || !int.TryParse(values.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var every)
                || every is <= 0 or > MaxInterval)
                return new Song(null, None: true);

            var stream = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            // The sound up to the block, and the byte that says how long that is.
            var bytes = new byte[16 * 1024];
            for (var left = every; left > 0;)
            {
                var read = await stream.ReadAsync(bytes.AsMemory(0, Math.Min(left, bytes.Length)), limit.Token)
                    .ConfigureAwait(false);
                if (read == 0) return null;
                left -= read;
            }
            await stream.ReadExactlyAsync(bytes.AsMemory(0, 1), limit.Token).ConfigureAwait(false);
            var length = bytes[0] * 16;
            await stream.ReadExactlyAsync(bytes.AsMemory(0, length), limit.Token).ConfigureAwait(false);
            return new Song(IcyMetadata.Title(bytes.AsSpan(0, length)));
        }
        // A station that is gone, silent or odd: the page asks again.
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null;
        }
    }
}
