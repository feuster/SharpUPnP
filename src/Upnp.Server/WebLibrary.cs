using Microsoft.Extensions.Logging;
using System.Net.NetworkInformation;
using System.Net;
using WebRequest = Upnp.WebServer.WebRequest;
using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Upnp.Core;
using Upnp.WebServer;

namespace Upnp.Server;

/// <summary>A library for a browser: "api/browse?id=&amp;start=" lists a folder as JSON and
/// "api/search?q=&amp;start=" what has the text in its title; the pages that show them come from the
/// application.</summary>
internal sealed class WebLibrary(IContentLibrary library, IWebContentProvider pages,
    FFmpegConverter? converter = null, WebFiles? files = null) : IWebContentProvider, IWebRequestHandler
{
    private const int PageSize = 100;
    private const int MaxSearch = 200;
    // Parents are followed for the breadcrumbs; a library of others might go in circles.
    private const int MaxDepth = 64;

    private PreviewStore? Previews => (library as FolderLibrary)?.Previews;

    public async ValueTask<WebReply?> HandleAsync(WebRequest request, CancellationToken ct)
    {
        if (request is { Path: "api/previews", Method: "DELETE" or "POST" }
                or { Path: "api/previews/run", Method: "DELETE" } && Previews is { } previews)
        {
            // A login, or this computer itself: its tray icon has no password.
            if (files?.Known(request.Token) != true && !IsThisComputer(request.Source)) return new(401);
            if (request.Method == "POST") return MakePreviews(previews);
            if (request.Path == "api/previews") return await DeletePreviewsAsync(previews).ConfigureAwait(false);
            await HaltAsync().ConfigureAwait(false);
            return new(204);
        }
        return files is null ? null : await files.HandleAsync(request, ct).ConfigureAwait(false);
    }

    // The one run that makes the missing previews.
    private readonly Lock _making = new();
    private CancellationTokenSource? _stop;

    internal Task Made { get; private set; } = Task.CompletedTask;

    private WebReply MakePreviews(PreviewStore previews)
    {
        if (!previews.Saving || converter is null) return new(409);
        lock (_making)
        {
            if (Made.IsCompleted)
            {
                _stop = CancellationTokenSource.CreateLinkedTokenSource(_conversions.Ending);
                var until = _stop.Token;
                Made = Task.Run(() => MakeMissingAsync((FolderLibrary)library, converter, previews, until));
            }
        }
        return new(202);
    }

    // What the page would ask for, one after the other, with ffmpeg at idle priority. What is listed at the start.
    private async Task MakeMissingAsync(FolderLibrary folders, FFmpegConverter ffmpeg, PreviewStore previews,
        CancellationToken ct)
    {
        var items = folders.Listed.OfType<DidlItem>()
            // With a picture of its own the page shows that one.
            .Where(i => i.AlbumArtUri is null && i.Resources is [var r, ..]
                && (r.ProtocolInfo.ContentFormat.StartsWith("video/", StringComparison.Ordinal)
                    || r.ProtocolInfo.ContentFormat.StartsWith("image/", StringComparison.Ordinal)))
            .DistinctBy(i => i.Resources[0].Uri);
        foreach (var item in items)
        {
            if (ct.IsCancellationRequested) return;
            try
            {
                var resource = item.Resources[0];
                if (await FileOfAsync(resource, ct).ConfigureAwait(false) is not { } file
                    || previews.PathFor(file) is not { } kept || File.Exists(kept)) continue;
                var mime = resource.ProtocolInfo.ContentFormat;
                byte[]? picture;
                if (mime.StartsWith("image/", StringComparison.Ordinal))
                    picture = await ffmpeg.PhotoThumbnailAsync(file, mime, ct, background: true).ConfigureAwait(false);
                else
                    picture = await ffmpeg.ProbeAsync(file, ct, background: true).ConfigureAwait(false) is { } source
                        ? await ffmpeg.ThumbnailAsync(file, source, ct, background: true).ConfigureAwait(false) : null;
                if (picture is null) continue;
                previews.Save(kept, picture);
                // A full drive: going on would only cost time.
                if (previews.Failed) return;
            }
            // One file that cannot be read, or takes too long, does not end the run.
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                if (!ct.IsCancellationRequested) UpnpDiagnostics.Report(e);
            }
        }
    }

    // The library decides what may be opened; ffmpeg needs the file itself, to jump around in it.
    private async ValueTask<string?> FileOfAsync(DidlResource resource, CancellationToken ct)
    {
        if (resource.Uri.OriginalString is not ['m', 'e', 'd', 'i', 'a', '/', .. var key]) return null;
        var media = await library.OpenMediaAsync(Uri.UnescapeDataString(key), ct).ConfigureAwait(false);
        if (media is null) return null;
        await using (media.Content.ConfigureAwait(false))
            return (media.Content as FileStream)?.Name;
    }

    // Ends the run, if there is one, and waits until it has.
    private Task HaltAsync()
    {
        lock (_making)
        {
            _stop?.Cancel();
            return Made;
        }
    }

    private async ValueTask<WebReply> DeletePreviewsAsync(PreviewStore previews)
    {
        // Or a picture on its way would come back.
        await HaltAsync().ConfigureAwait(false);
        var all = previews.DeleteAll();
        _thumbnails.Clear();
        return new(all ? 204 : 500);
    }

    private static bool IsThisComputer(IPAddress source)
    {
        if (source.IsIPv4MappedToIPv6) source = source.MapToIPv4();
        return IPAddress.IsLoopback(source) || NetworkInterface.GetAllNetworkInterfaces()
            .SelectMany(a => a.GetIPProperties().UnicastAddresses).Any(a => a.Address.Equals(source));
    }

    // What the About window shows, and whether the page shall take video pictures from the server.
    private WebContent PreviewState(PreviewStore previews)
    {
        var (bytes, count) = previews.Total();
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            // The page offers what needs ffmpeg only where there is one.
            json.WriteBoolean("converts", converter is not null);
            json.WriteBoolean("save", previews.Saving && converter is not null);
            json.WriteNumber("bytes", bytes);
            json.WriteNumber("count", count);
            json.WriteBoolean("failed", previews.Failed);
            json.WriteBoolean("running", !Made.IsCompleted);
            json.WriteEndObject();
        }
        return new(buffer.WrittenMemory, "application/json; charset=utf-8");
    }

    public async ValueTask<WebContent?> GetAsync(string path, IReadOnlyDictionary<string, string> query,
        CancellationToken ct)
    {
        if (path is "api/info" or "api/stream" or "api/thumb" or "api/subtitles")
            return await ConvertAsync(path, query, ct).ConfigureAwait(false);
        if (path == "api/previews") return Previews is { } previews ? PreviewState(previews) : null;
        if (path == "api/song") return await SongAsync(query, ct).ConfigureAwait(false);
        if (path == "api/search") return await SearchAsync(query, ct).ConfigureAwait(false);
        if (path == "api/status") return library is IScanProgress scan ? Status(scan.Progress) : null;
        if (path != "api/browse") return await pages.GetAsync(path, query, ct).ConfigureAwait(false);

        var id = query.GetValueOrDefault("id") is { Length: > 0 } asked ? asked : "0";
        var start = Start(query);
        if (await library.GetAsync(id, ct).ConfigureAwait(false) is not DidlContainer folder) return null;

        var trail = new List<DidlObject> { folder };
        while (trail.Count < MaxDepth && trail[^1].ParentId != "-1"
            && await library.GetAsync(trail[^1].ParentId, ct).ConfigureAwait(false) is { } parent)
            trail.Add(parent);
        var page = await library.GetChildrenAsync(id, start, PageSize, [], ct).ConfigureAwait(false);

        return Listing(trail, page);
    }

    private readonly StationSongs _songs = new();

    internal TimeSpan SongLimit { set => _songs.Limit = value; }

    // "api/song?id=" is what a station of a playlist plays. An id, never an address: the library says what is asked.
    private async ValueTask<WebContent?> SongAsync(IReadOnlyDictionary<string, string> query, CancellationToken ct)
    {
        if (query.GetValueOrDefault("id") is not { Length: > 0 } id
            || await library.GetAsync(id, ct).ConfigureAwait(false) is not DidlItem { Resources: [var resource, ..] }
            || resource.Uri is not { IsAbsoluteUri: true, Scheme: "http" or "https" } station
            // HLS has no such blocks.
            || resource.ProtocolInfo.ContentFormat.EndsWith("mpegurl", StringComparison.OrdinalIgnoreCase)
            || await _songs.AskAsync(station, ct).ConfigureAwait(false) is not { } song)
            return null;

        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            if (song.Title is { } title) json.WriteString("title", title);
            if (song.None) json.WriteBoolean("none", true);
            json.WriteEndObject();
        }
        return new(buffer.WrittenMemory, "application/json; charset=utf-8");
    }

    private static WebContent Status(ScanProgress progress)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteBoolean("scanning", progress.Scanning);
            json.WriteBoolean("listing", progress.Listing);
            json.WriteNumber("files", progress.Files);
            if (progress.Total is { } total) json.WriteNumber("total", total);
            json.WriteNumber("update", progress.Update);
            json.WriteEndObject();
        }
        return new(buffer.WrittenMemory, "application/json; charset=utf-8");
    }

    private static int Start(IReadOnlyDictionary<string, string> query)
    {
        _ = int.TryParse(query.GetValueOrDefault("start"), NumberStyles.None, CultureInfo.InvariantCulture,
            out var start);
        return start;
    }

    private async ValueTask<WebContent?> SearchAsync(IReadOnlyDictionary<string, string> query, CancellationToken ct)
    {
        var text = query.GetValueOrDefault("q")?.Trim() ?? "";
        if (text.Length > MaxSearch) text = text[..MaxSearch];
        var page = new BrowseResult([], 0);
        if (text.Length > 0)
        {
            var quoted = text.Replace("\\", "\\\\").Replace("\"", "\\\"");
            page = await library.SearchAsync("0", SearchCriteria.Parse($"dc:title contains \"{quoted}\""),
                Start(query), PageSize, [], ct).ConfigureAwait(false);
        }
        return Listing([], page);
    }

    private static WebContent Listing(IReadOnlyList<DidlObject> trail, BrowseResult page)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteStartArray("path");
            for (var i = trail.Count - 1; i >= 0; i--)
            {
                json.WriteStartObject();
                json.WriteString("id", trail[i].Id);
                json.WriteString("title", trail[i].Title);
                // Only folders of the disk take files.
                if (trail[i].UpnpClass == "object.container.storageFolder") json.WriteBoolean("storage", true);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteNumber("total", page.TotalMatches);
            json.WriteStartArray("items");
            foreach (var entry in page.Objects) Write(json, entry);
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return new(buffer.WrittenMemory, "application/json; charset=utf-8");
    }

    private readonly Conversions _conversions = new();
    private readonly ConcurrentDictionary<string, byte[]> _thumbnails = new(StringComparer.Ordinal);
    // The pictures of the chapter bar, apart: a long film must not push out those of the folders.
    private readonly ConcurrentDictionary<string, byte[]> _places = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte[]> _texts = new(StringComparer.Ordinal);
    // Films that only software could convert: not tried the other way again at every jump.
    private readonly ConcurrentDictionary<string, byte> _plain = new(StringComparer.Ordinal);

    /// <summary>Ends the conversions that run.</summary>
    public void Close() => _conversions.Close();

    // Seeking asks for the same file again and again.
    private readonly ConcurrentDictionary<string, ConversionSource> _sources = new(StringComparer.Ordinal);

    // "api/info?id=&viewer=" says how long a file is and whether it has to be converted;
    // "api/stream?id=&viewer=&start=" converts it, "api/thumb?id=" is a picture of a video the browser cannot read
    // (with "at=" of one place in it),
    // "api/subtitles?id=&track=" is a subtitle track of it as WebVTT, with the times of the whole file.
    // Without ffmpeg none of them is there.
    private async ValueTask<WebContent?> ConvertAsync(string path, IReadOnlyDictionary<string, string> query,
        CancellationToken ct)
    {
        if (converter is null || query.GetValueOrDefault("id") is not { Length: > 0 } id) return null;
        if (await library.GetAsync(id, ct).ConfigureAwait(false) is not DidlItem { Resources: [var resource, ..] }
            || await FileOfAsync(resource, ct).ConfigureAwait(false) is not { } file)
            return null;

        using var until = CancellationTokenSource.CreateLinkedTokenSource(ct, _conversions.Ending);
        var version = $"{file}|{File.GetLastWriteTimeUtc(file).Ticks}";
        // A photo needs no description first.
        var photo = path == "api/thumb" && resource.ProtocolInfo.ContentFormat.StartsWith("image/", StringComparison.Ordinal);
        // "api/thumb?id=&at=": a picture of one place of a film, for the chapter bar. Never kept on disk.
        int? at = path == "api/thumb" && !photo && double.TryParse(query.GetValueOrDefault("at"),
            NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var place) && double.IsFinite(place)
            ? (int)Math.Min(place, int.MaxValue) : null;

        // A saved preview needs neither ffmpeg nor its description of the file.
        var kept = path == "api/thumb" && at is null && Previews is { Saving: true } store ? store.PathFor(file) : null;
        if (kept is not null && Previews!.Find(kept) is { } saved) return new(saved, "image/jpeg");

        ConversionSource? source = null;
        if (!photo && !_sources.TryGetValue(version, out source))
        {
            source = await converter.ProbeAsync(file, until.Token).ConfigureAwait(false);
            if (source is null) return null;
            if (_sources.Count >= 1000) _sources.Clear();
            _sources[version] = source;
        }

        if (photo)
        {
            if (!_thumbnails.TryGetValue(version, out var small))
            {
                small = await converter.PhotoThumbnailAsync(file, resource.ProtocolInfo.ContentFormat, until.Token)
                    .ConfigureAwait(false) ?? [];
                Remember(version, small);
            }
            return Preview(kept, small);
        }

        if (at is { } second)
        {
            if (source!.VideoCodec is null) return null;
            second = Math.Clamp(second, 0, Math.Max(0, (int)source.Seconds - 1));
            var spot = $"{version}|{second}";
            if (!_places.TryGetValue(spot, out var frame))
            {
                frame = await converter.FrameAsync(file, second, until.Token).ConfigureAwait(false) ?? [];
                if (_places.Count >= 300) _places.Clear();
                _places[spot] = frame;
            }
            return frame.Length == 0 ? null : new(frame, "image/jpeg");
        }

        if (path == "api/thumb")
        {
            if (!_thumbnails.TryGetValue(version, out var picture))
            {
                // Nothing found is remembered, too: trying again would cost as much.
                picture = await converter.ThumbnailAsync(file, source!, until.Token).ConfigureAwait(false) ?? [];
                Remember(version, picture);
            }
            return Preview(kept, picture);
        }

        if (path == "api/subtitles")
        {
            if (!int.TryParse(query.GetValueOrDefault("track"), NumberStyles.None, CultureInfo.InvariantCulture,
                    out var wanted))
                return null;
            var beside = wanted >= FFmpegConverter.FirstFileTrack
                ? FFmpegConverter.SubtitleFiles(file).FirstOrDefault(f => f.Track.Track == wanted).Path : null;
            if (beside is null && !source!.Subtitles.Any(s => s.Track == wanted)) return null;
            var which = beside is null ? $"{version}|{wanted}"
                : $"{beside}|{File.GetLastWriteTimeUtc(beside).Ticks}";
            if (!_texts.TryGetValue(which, out var text))
            {
                text = await (beside is null ? converter.SubtitlesAsync(file, wanted, until.Token)
                    : converter.SubtitleFileAsync(beside, until.Token)).ConfigureAwait(false);
                if (text is null) return null;
                if (_texts.Count >= 20) _texts.Clear();
                _texts[which] = text;
            }
            return new(text, "text/vtt; charset=utf-8");
        }

        var viewer = query.GetValueOrDefault("viewer") ?? "";
        if (path == "api/info")
        {
            var buffer = new ArrayBufferWriter<byte>();
            using (var json = new Utf8JsonWriter(buffer))
            {
                json.WriteStartObject();
                json.WriteNumber("seconds", source!.Seconds);
                json.WriteBoolean("convert", source.SilentInBrowsers);
                json.WriteBoolean("busy", _conversions.Busy(viewer));
                json.WriteStartArray("tracks");
                for (var i = 0; i < source.Languages.Count; i++)
                {
                    json.WriteStartObject();
                    json.WriteString("language", source.Languages[i]);
                    json.WriteString("title", source.Titles[i]);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteStartArray("chapters");
                foreach (var chapter in source.Chapters)
                {
                    json.WriteStartObject();
                    json.WriteNumber("start", chapter.Start);
                    json.WriteString("title", chapter.Title);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteStartArray("subtitles");
                IEnumerable<SubtitleTrack> beside = source.VideoCodec is null
                    ? [] : FFmpegConverter.SubtitleFiles(file).Select(f => f.Track);
                foreach (var subtitle in source.Subtitles.Concat(beside))
                {
                    json.WriteStartObject();
                    json.WriteNumber("track", subtitle.Track);
                    json.WriteString("language", subtitle.Language);
                    json.WriteString("title", subtitle.Title);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteEndObject();
            }
            return new(buffer.WrittenMemory, "application/json; charset=utf-8");
        }

        var start = double.TryParse(query.GetValueOrDefault("start"), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var asked) && double.IsFinite(asked)
            ? Math.Clamp(asked, 0, Math.Max(0, source!.Seconds - 1)) : 0;
        _ = int.TryParse(query.GetValueOrDefault("audio"), NumberStyles.None, CultureInfo.InvariantCulture,
            out var track);
        track = Math.Clamp(track, 0, Math.Max(0, source!.Languages.Count - 1));
        var exact = query.GetValueOrDefault("exact") == "1";
        // The viewer's own choice; without one the server's.
        var mode = FFmpegConverter.ParseMode(query.GetValueOrDefault("conversion"));
        var plain = _plain.ContainsKey(version);
        // Why the first attempt gave nothing, for the log.
        string? reason = null;
        Func<Process> Converting(bool software) =>
            () => converter.Convert(file, source, start, track, exact, mode, software,
                software ? null : line => reason = line);
        // Only if software would do anything else.
        var fallback = !plain && !FFmpegConverter.Arguments(file, source, start, track, exact, mode ?? converter.Mode,
                encoder: converter.HardwareEncoder, software: converter.SoftwareDecoding)
            .SequenceEqual(FFmpegConverter.Arguments(file, source, start, track, exact, mode ?? converter.Mode, true))
            ? Converting(true) : null;
        return new(default, source.VideoCodec is null ? "audio/mp4" : "video/mp4")
        {
            Open = _ => ValueTask.FromResult(
                _conversions.Start(viewer, Converting(plain), fallback, () =>
                {
                    _plain[version] = 0;
                    (library as FolderLibrary)?.Logger.LogWarning("Only software could convert {File}: {Reason}",
                        file, reason ?? "ffmpeg gave no message");
                })),
        };
    }

    // Also for one out of memory: writing it may work by now.
    private WebContent? Preview(string? kept, byte[] picture)
    {
        if (picture.Length == 0) return null;
        if (kept is not null) Previews!.Save(kept, picture);
        return new(picture, "image/jpeg");
    }

    private void Remember(string version, byte[] picture)
    {
        if (_thumbnails.Count >= 500) _thumbnails.Clear();
        _thumbnails[version] = picture;
    }

    private static void Write(Utf8JsonWriter json, DidlObject entry)
    {
        json.WriteStartObject();
        json.WriteString("id", entry.Id);
        json.WriteString("title", entry.Title);
        if (entry is DidlContainer folder)
        {
            json.WriteBoolean("folder", true);
            if (folder.UpnpClass == "object.container.playlistContainer") json.WriteBoolean("playlist", true);
            if (folder.ChildCount is { } count) json.WriteNumber("count", count);
        }
        else if (entry is DidlItem { Resources: [var resource, ..] })
        {
            json.WriteString("url", resource.Uri.OriginalString);
            json.WriteString("mime", resource.ProtocolInfo.ContentFormat);
            if (resource.Size is { } size) json.WriteNumber("size", size);
            if (resource.Duration is { } duration) json.WriteNumber("seconds", (long)duration.TotalSeconds);
            if (resource.Resolution is { } resolution) json.WriteString("resolution", resolution);
        }
        if (entry.Artist is { } artist) json.WriteString("artist", artist);
        if (entry.AlbumArtUri is { } art) json.WriteString("art", art.OriginalString);
        json.WriteEndObject();
    }
}
