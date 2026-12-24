using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Http;
using Upnp.Core;

namespace Upnp.WebServer;

/// <summary>A new event subscription.</summary>
/// <param name="Service">The last segment of the event URL.</param>
/// <param name="Callbacks">Where to send events, in the order to try. All point to the sender.</param>
/// <param name="Timeout">The requested duration, or null.</param>
/// <param name="RemoteAddress">The subscriber.</param>
/// <param name="LocalAddress">The address the request arrived on.</param>
public sealed record SubscribeRequest(string Service, IReadOnlyList<Uri> Callbacks, TimeSpan? Timeout,
    IPAddress RemoteAddress, IPAddress LocalAddress);

/// <summary>An accepted subscription or renewal.</summary>
/// <param name="Sid">Subscription id, "uuid:...".</param>
/// <param name="Timeout">The granted duration.</param>
/// <param name="ResponseSent">Runs once the subscriber has the SID; the initial event must not be sent before.</param>
public sealed record SubscriptionResult(string Sid, TimeSpan Timeout, Action? ResponseSent = null);

/// <summary>Holds the subscriptions of a device.</summary>
public interface IEventSubscriptionHandler
{
    /// <summary>Whether there is such a service: a subscription to another is answered with 404.</summary>
    bool Knows(string service) => true;

    /// <summary>Accepts a subscription, or returns null when there is no room for one.</summary>
    SubscriptionResult? Subscribe(SubscribeRequest request);

    /// <summary>Extends a subscription, or returns null when the SID is unknown.</summary>
    SubscriptionResult? Renew(string service, string sid, TimeSpan? timeout);

    /// <summary>Ends a subscription. False when the SID is unknown.</summary>
    bool Unsubscribe(string service, string sid);
}

/// <summary>A received event.</summary>
/// <param name="Token">The last segment of the callback URL.</param>
/// <param name="Sid">Subscription id.</param>
/// <param name="Sequence">Event number, 0 for the initial event.</param>
/// <param name="Properties">Variable names and values.</param>
/// <param name="RemoteAddress">The sender.</param>
public sealed record GenaNotification(string Token, string Sid, uint Sequence,
    IReadOnlyDictionary<string, string> Properties, IPAddress RemoteAddress);

/// <summary>Receives events of subscriptions made elsewhere.</summary>
public interface IEventNotificationSink
{
    /// <summary>Takes an event. False when no such subscription exists.</summary>
    ValueTask<bool> OnNotifyAsync(GenaNotification notification, CancellationToken ct);
}

internal static class GenaEndpoint
{
    private const int MaxNotifyBytes = 256 * 1024;
    private const int MaxCallbacks = 4;

    /// <summary>SUBSCRIBE and UNSUBSCRIBE (UDA 1.1, 4.1).</summary>
    public static Task SubscriptionAsync(HttpContext context, IEventSubscriptionHandler handler, string service,
        IPAddress local)
    {
        if (!RequestGuard.Allow(context, "SUBSCRIBE", "UNSUBSCRIBE")) return Task.CompletedTask;
        var headers = context.Request.Headers;
        var sid = headers["SID"].ToString();
        var hasSid = headers.ContainsKey("SID");
        if (hasSid && (headers.ContainsKey("NT") || headers.ContainsKey("CALLBACK")))
            return Status(context, StatusCodes.Status400BadRequest);

        if (context.Request.Method == "UNSUBSCRIBE")
        {
            return Status(context, sid.Length > 0 && handler.Unsubscribe(service, sid)
                ? StatusCodes.Status200OK
                : StatusCodes.Status412PreconditionFailed);
        }

        var timeout = Timeout(headers["TIMEOUT"].ToString());
        SubscriptionResult? result;
        if (hasSid)
        {
            result = sid.Length > 0 ? handler.Renew(service, sid, timeout) : null;
            if (result is null) return Status(context, StatusCodes.Status412PreconditionFailed);
        }
        else
        {
            var remote = context.Connection.RemoteIpAddress!;
            var callbacks = Callbacks(headers["CALLBACK"].ToString(), remote);
            if (headers["NT"] != "upnp:event" || callbacks.Count == 0)
                return Status(context, StatusCodes.Status412PreconditionFailed);
            if (!handler.Knows(service)) return Status(context, StatusCodes.Status404NotFound);
            result = handler.Subscribe(new(service, callbacks, timeout, remote, local));
            if (result is null) return Status(context, StatusCodes.Status503ServiceUnavailable);
        }

        context.Response.Headers["SID"] = result.Sid;
        context.Response.Headers["TIMEOUT"] =
            string.Create(CultureInfo.InvariantCulture, $"Second-{(long)result.Timeout.TotalSeconds}");
        context.Response.ContentLength = 0;
        if (result.ResponseSent is { } sent)
        {
            context.Response.OnCompleted(() =>
            {
                try
                {
                    sent();
                }
                catch (Exception e)
                {
                    UpnpDiagnostics.Report(e);
                }
                return Task.CompletedTask;
            });
        }
        return Task.CompletedTask;
    }

    /// <summary>NOTIFY (UDA 1.1, 4.2).</summary>
    public static async Task NotifyAsync(HttpContext context, IEventNotificationSink sink, string token)
    {
        if (!RequestGuard.Allow(context, "NOTIFY")) return;
        var headers = context.Request.Headers;
        if (!headers.ContainsKey("NT") || !headers.ContainsKey("NTS")
            || !uint.TryParse(headers["SEQ"].ToString(), NumberStyles.None, CultureInfo.InvariantCulture,
                out var sequence))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        var sid = headers["SID"].ToString();
        if (headers["NT"] != "upnp:event" || headers["NTS"] != "upnp:propchange" || sid.Length == 0)
        {
            context.Response.StatusCode = StatusCodes.Status412PreconditionFailed;
            return;
        }

        var body = await RequestGuard.ReadBodyAsync(context, MaxNotifyBytes).ConfigureAwait(false);
        IReadOnlyDictionary<string, string> properties;
        try
        {
            properties = GenaPropertySetSerializer.Read(body);
        }
        catch (UpnpParseException)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var known = await sink.OnNotifyAsync(
            new(token, sid, sequence, properties, context.Connection.RemoteIpAddress!), context.RequestAborted)
            .ConfigureAwait(false);
        context.Response.StatusCode = known ? StatusCodes.Status200OK : StatusCodes.Status412PreconditionFailed;
    }

    private static Task Status(HttpContext context, int status)
    {
        context.Response.StatusCode = status;
        return Task.CompletedTask;
    }

    // Only HTTP to the sender's own address, or anyone could make this device send traffic anywhere
    // (CVE-2020-12695, CallStranger).
    private static List<Uri> Callbacks(string header, IPAddress sender)
    {
        var result = new List<Uri>();
        foreach (var part in header.Split('<').Skip(1))
        {
            // Each one may be tried for every event: a few are plenty.
            if (result.Count == MaxCallbacks) break;
            var end = part.IndexOf('>');
            if (end > 0 && Uri.TryCreate(part[..end], UriKind.Absolute, out var uri)
                && uri.Scheme == Uri.UriSchemeHttp && IPAddress.TryParse(uri.DnsSafeHost, out var host)
                && host.GetAddressBytes().AsSpan().SequenceEqual(sender.GetAddressBytes()))
                result.Add(uri);
        }
        return result;
    }

    /// <summary>"Second-N"; null for anything else, including the deprecated "Second-infinite".</summary>
    private static TimeSpan? Timeout(string header) =>
        header.StartsWith("Second-", StringComparison.OrdinalIgnoreCase)
        && int.TryParse(header.AsSpan("Second-".Length), NumberStyles.None, CultureInfo.InvariantCulture,
            out var seconds) && seconds > 0
            ? TimeSpan.FromSeconds(seconds)
            : null;
}
