namespace Upnp.WebServer;

/// <summary>A document to answer a browser with.</summary>
/// <param name="Body">The bytes.</param>
/// <param name="ContentType">Content type.</param>
public sealed record WebContent(ReadOnlyMemory<byte> Body, string ContentType)
{
    /// <summary>Instead of <see cref="Body"/>, for content that is made while it is sent and whose length is not
    /// known. Not called for HEAD; null means too busy. The server disposes the stream, also when the client
    /// leaves or takes nothing for a long time.</summary>
    public Func<CancellationToken, ValueTask<Stream?>>? Open { get; init; }
}

/// <summary>Pages for browsers, served below "web/".</summary>
public interface IWebContentProvider
{
    /// <summary>Returns a document, or null when there is none.</summary>
    /// <param name="path">The part of the URL after "web/"; "" for the start page. Look it up, never use it as a
    /// file path.</param>
    /// <param name="query">The query parameters.</param>
    /// <param name="ct">The client left.</param>
    ValueTask<WebContent?> GetAsync(string path, IReadOnlyDictionary<string, string> query, CancellationToken ct);
}
