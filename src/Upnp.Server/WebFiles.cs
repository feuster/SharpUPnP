using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using Upnp.WebServer;

namespace Upnp.Server;

/// <summary>Upload and delete for the web page: "api/login" gives a token, which "api/file" wants.</summary>
internal sealed class WebFiles(IFileLibrary library, FileStore files, LoginGuard guard, TimeProvider? time = null)
{
    private const int MaxTokens = 100;
    private const int MaxLogin = 4096;
    private static readonly TimeSpan Life = TimeSpan.FromHours(12);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<string, DateTimeOffset> _tokens = new(StringComparer.Ordinal);

    public async ValueTask<WebReply?> HandleAsync(WebRequest request, CancellationToken ct) =>
        (request.Path, request.Method) switch
        {
            // Tells the page to offer the login.
            ("api/write", "GET") => new(200, "{}"u8.ToArray()),
            ("api/login", "PUT") => await LoginAsync(request, ct).ConfigureAwait(false),
            ("api/file", "PUT") => await UploadAsync(request, ct).ConfigureAwait(false),
            ("api/file", "DELETE") => Delete(request),
            _ => null,
        };

    private async Task<WebReply> LoginAsync(WebRequest request, CancellationToken ct)
    {
        if (request.Length is not > 0 and <= MaxLogin) return new(400);
        string? user, password;
        try
        {
            using var document = await JsonDocument.ParseAsync(request.Body(MaxLogin), cancellationToken: ct)
                .ConfigureAwait(false);
            user = document.RootElement.GetProperty("user").GetString();
            password = document.RootElement.GetProperty("password").GetString();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return new(400);
        }
        var result = await guard.CheckAsync(request.Source, user ?? "", password ?? "", ct).ConfigureAwait(false);
        if (result != LoginResult.Ok) return new(result == LoginResult.Blocked ? 429 : 401);

        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        lock (_tokens)
        {
            var now = _time.GetUtcNow();
            foreach (var old in _tokens.Where(t => t.Value <= now).Select(t => t.Key).ToList()) _tokens.Remove(old);
            if (_tokens.Count >= MaxTokens) _tokens.Remove(_tokens.MinBy(t => t.Value).Key);
            _tokens[token] = now + Life;
        }
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("token", token);
            json.WriteEndObject();
        }
        return new(200, buffer.WrittenMemory);
    }

    internal bool Known(string? token)
    {
        if (token is null) return false;
        lock (_tokens) return _tokens.TryGetValue(token, out var until) && until > _time.GetUtcNow();
    }

    private async Task<WebReply> UploadAsync(WebRequest request, CancellationToken ct)
    {
        if (!Known(request.Token)) return new(401);
        if (request.Query.GetValueOrDefault("folder") is not { } id || library.FolderPath(id) is not { } folder)
            return new(404);
        if (request.Query.GetValueOrDefault("name") is not { } name) return new(400);
        if (request.Length is not { } length) return new(411);
        // No limit of its own: the free space is the limit, and the store looks at it.
        var result = await files.SaveAsync(folder, name, request.Body(null), length, ct).ConfigureAwait(false);
        return Reply(result, 201);
    }

    private WebReply Delete(WebRequest request)
    {
        if (!Known(request.Token)) return new(401);
        return request.Query.GetValueOrDefault("id") is { } id && library.FilePath(id) is { } path
            ? Reply(files.Delete(path), 204) : new(404);
    }

    private static WebReply Reply(FileResult result, int done) => new(result switch
    {
        FileResult.Ok => done,
        FileResult.Exists => 409,
        FileResult.BadName or FileResult.Incomplete => 400,
        FileResult.BadType => 415,
        FileResult.NoSpace => 507,
        FileResult.Busy => 503,
        FileResult.NotFound => 404,
        _ => 403,
    });
}
