using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;

namespace Upnp.WebServer;

/// <summary>Content to stream.</summary>
/// <param name="Content">The bytes; seekable, so that ranges work. The server disposes it.</param>
/// <param name="MimeType">Content type.</param>
/// <param name="LastModified">For conditional requests.</param>
public sealed record MediaResource(Stream Content, string MimeType, DateTimeOffset? LastModified = null);

/// <summary>Opens media or artwork.</summary>
public interface IMediaResourceProvider
{
    /// <summary>Opens a resource, or returns null when there is none with this id.</summary>
    /// <param name="resourceId">The rest of the URL, percent-decoded except for %2F, so it can contain slashes,
    /// backslashes and dots. Look it up, never use it as a path; hand out ids that need no encoding.</param>
    /// <param name="ct">The client left.</param>
    ValueTask<MediaResource?> GetAsync(string resourceId, CancellationToken ct);
}

internal static class MediaEndpoint
{
    public static async Task HandleAsync(HttpContext context, IMediaResourceProvider provider, string id)
    {
        if (!RequestGuard.Allow(context, HttpMethods.Get, HttpMethods.Head)) return;
        var resource = await provider.GetAsync(id, context.RequestAborted).ConfigureAwait(false);
        if (resource is null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        // Also when the result fails before it runs; a second dispose does nothing.
        await using var content = resource.Content.ConfigureAwait(false);

        // A paused player stops reading for as long as it likes; Kestrel would cut a slow reader off.
        if (context.Features.Get<IHttpMinResponseDataRateFeature>() is { } rate) rate.MinDataRate = null;

        // A browser must not take a file for something else than its type says.
        context.Response.Headers.XContentTypeOptions = "nosniff";
        context.Response.Headers["transferMode.dlna.org"] = DlnaHeaders.TransferMode(resource.MimeType);
        if (context.Request.Headers["getcontentFeatures.dlna.org"] == "1")
            context.Response.Headers["contentFeatures.dlna.org"] = DlnaHeaders.ContentFeatures(resource.MimeType);

        await Results.File(resource.Content, resource.MimeType, lastModified: resource.LastModified,
            enableRangeProcessing: true).ExecuteAsync(context).ConfigureAwait(false);
    }
}
