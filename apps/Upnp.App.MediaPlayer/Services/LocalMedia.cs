using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Upnp.App.MediaPlayer.ViewModels;
using Upnp.Client;
using Upnp.Core;

namespace Upnp.App.MediaPlayer.Services;

/// <summary>
/// Plays files of this computer. They are served on 127.0.0.1, so the renderer takes http and nothing else, and no
/// path reaches a controller. Only files the user chose are served, each by a number behind a random token.
/// </summary>
internal sealed class LocalMedia : IAsyncDisposable
{
    private const int MaxFiles = 5000;
    private const int MaxCover = 10 * 1024 * 1024;
    private const string Audio = "object.item.audioItem.musicTrack";
    private const string Video = "object.item.videoItem";
    private const string Image = "object.item.imageItem.photo";

    private static readonly Dictionary<string, (string Mime, string Class)> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".mp3"] = ("audio/mpeg", Audio), [".m4a"] = ("audio/mp4", Audio), [".m4b"] = ("audio/mp4", Audio),
        [".aac"] = ("audio/aac", Audio), [".flac"] = ("audio/flac", Audio), [".ogg"] = ("audio/ogg", Audio),
        [".oga"] = ("audio/ogg", Audio), [".opus"] = ("audio/opus", Audio), [".wav"] = ("audio/wav", Audio),
        [".wma"] = ("audio/x-ms-wma", Audio), [".aif"] = ("audio/aiff", Audio), [".aiff"] = ("audio/aiff", Audio),
        [".mp4"] = ("video/mp4", Video), [".m4v"] = ("video/mp4", Video), [".mkv"] = ("video/x-matroska", Video),
        [".webm"] = ("video/webm", Video), [".avi"] = ("video/x-msvideo", Video), [".mpg"] = ("video/mpeg", Video),
        [".mpeg"] = ("video/mpeg", Video), [".ts"] = ("video/mp2t", Video), [".m2ts"] = ("video/mp2t", Video),
        [".mov"] = ("video/quicktime", Video), [".wmv"] = ("video/x-ms-wmv", Video), [".flv"] = ("video/x-flv", Video),
        [".3gp"] = ("video/3gpp", Video), [".jpg"] = ("image/jpeg", Image), [".jpeg"] = ("image/jpeg", Image),
        [".png"] = ("image/png", Image), [".gif"] = ("image/gif", Image), [".bmp"] = ("image/bmp", Image),
    };

    /// <summary>For the file dialog.</summary>
    public static IReadOnlyList<string> Patterns { get; } = [.. Types.Keys.Select(end => "*" + end)];

    private readonly Lock _lock = new();
    private readonly List<string> _files = [];
    private readonly string _token = Guid.NewGuid().ToString("N");
    private Task<string>? _base;
    private WebApplication? _server;

    /// <summary>Plays the files, and all below the folders. Returns why nothing plays, else an empty text.</summary>
    public async Task<string> PlayAsync(IReadOnlyList<string> paths, IMediaRendererControl control)
    {
        try
        {
            // A folder may hold thousands, on a slow drive.
            var files = await Task.Run(() => Find(paths));
            if (files.Count == 0) return "No music, video or picture found there.";
            var root = await (_base ??= ListenAsync());
            var queue = new List<QueueEntry>(files.Count);
            foreach (var file in files)
            {
                int number;
                lock (_lock)
                {
                    number = _files.Count;
                    _files.Add(file);
                }
                var (mime, kind) = Types[Path.GetExtension(file)];
                var uri = new Uri($"{root}{number}");
                queue.Add(new(uri, new DidlItem(number.ToString(CultureInfo.InvariantCulture), "0",
                    Text.Clean(Path.GetFileNameWithoutExtension(file)), kind,
                    [new DidlResource(uri, new ProtocolInfo("http-get", "*", mime, "*"))])
                {
                    // Read only when asked for: a folder may hold thousands.
                    AlbumArtUri = kind == Audio ? new($"{root}art/{number}") : null,
                }));
            }
            await control.PlayQueueAsync(queue, 0, CancellationToken.None);
            return "";
        }
        catch (UpnpException e)
        {
            return e.Message;
        }
        catch (OperationCanceledException)
        {
            // Something else was started meanwhile.
            return "";
        }
        catch (Exception e)
        {
            UpnpDiagnostics.Report(e);
            return "The files could not be opened.";
        }
    }

    /// <summary>What of the paths can be played, folders by name. Pictures count only where there is nothing else:
    /// one would hold up the music behind it.</summary>
    internal static List<string> Find(IReadOnlyList<string> paths)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        var found = paths
            .SelectMany(path => Directory.Exists(path)
                ? Directory.EnumerateFiles(path, "*", options).Where(Playable).Take(MaxFiles)
                    .Order(StringComparer.CurrentCultureIgnoreCase)
                : (IEnumerable<string>)[path])
            .Where(Playable).Take(MaxFiles).Select(Path.GetFullPath).ToList();
        var running = found.Where(file => Types[Path.GetExtension(file)].Class != Image).ToList();
        return running.Count > 0 ? running : found;

        static bool Playable(string file) => Types.ContainsKey(Path.GetExtension(file));
    }

    private async Task<string> ListenAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
        _server = builder.Build();
        _server.Run(ServeAsync);
        await _server.StartAsync().ConfigureAwait(false);
        return $"{_server.Urls.Single()}/{_token}/";
    }

    private async Task ServeAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? "";
        var start = $"/{_token}/";
        string? file = null;
        var rest = path.StartsWith(start, StringComparison.Ordinal) ? path[start.Length..] : "";
        var art = rest.StartsWith("art/", StringComparison.Ordinal);
        if (int.TryParse(art ? rest.AsSpan(4) : rest, NumberStyles.None, null, out var number))
            lock (_lock) file = number < _files.Count ? _files[number] : null;
        // It may have gone since it was chosen.
        if (file is null || !File.Exists(file))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        if (art)
        {
            await (Cover(file) is var (data, type) ? Results.Bytes(data, type) : Results.NotFound())
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }
        await Results.File(file, Types[Path.GetExtension(file)].Mime, enableRangeProcessing: true)
            .ExecuteAsync(context).ConfigureAwait(false);
    }

    // The first picture in the tags. The file names its type: only pictures made of pixels, and none too large.
    private static (byte[] Data, string Type)? Cover(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var picture = new ATL.Track(stream, Types[Path.GetExtension(file)].Mime).EmbeddedPictures.FirstOrDefault();
            if (picture is null || picture.PictureData.Length > MaxCover) return null;
            var type = picture.MimeType.ToLowerInvariant();
            if (type is "image/jpg" or "image/pjpeg") type = "image/jpeg";
            return type is "image/jpeg" or "image/png" or "image/gif" or "image/bmp" or "image/webp"
                ? (picture.PictureData, type) : null;
        }
        // Code from outside: whatever it does with the file, there is just no cover.
        catch (Exception)
        {
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_server is null) return;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        await _server.StopAsync(limit.Token).ConfigureAwait(false);
        await _server.DisposeAsync().ConfigureAwait(false);
    }
}
