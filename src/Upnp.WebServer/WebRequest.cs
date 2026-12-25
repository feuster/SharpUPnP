using System.Net;

namespace Upnp.WebServer;

/// <summary>A call below "web/api/" that is more than reading a document.</summary>
/// <param name="Method">The HTTP method.</param>
/// <param name="Path">The part of the URL after "web/".</param>
/// <param name="Query">The query parameters.</param>
/// <param name="Source">Who asks.</param>
/// <param name="Token">The X-Token header, or null. No cookie is read: a browser sends none of this by itself.</param>
/// <param name="Length">The length of the body, when the sender says it.</param>
/// <param name="Body">Opens the body; the number lifts the usual limit of its size, null for none. Open it only
/// after the caller has been checked.</param>
public sealed record WebRequest(string Method, string Path, IReadOnlyDictionary<string, string> Query,
    IPAddress Source, string? Token, long? Length, Func<long?, Stream> Body);

/// <summary>The answer to a <see cref="WebRequest"/>.</summary>
/// <param name="Status">The HTTP status.</param>
/// <param name="Body">JSON, or nothing.</param>
public sealed record WebReply(int Status, ReadOnlyMemory<byte> Body = default);

/// <summary>Takes calls that change something. A <see cref="IWebContentProvider"/> may implement it too. The server
/// refuses a call that names a foreign origin before it gets here.</summary>
public interface IWebRequestHandler
{
    /// <summary>Returns null for what it does not take.</summary>
    ValueTask<WebReply?> HandleAsync(WebRequest request, CancellationToken ct);
}
