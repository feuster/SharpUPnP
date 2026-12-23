using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Upnp.Core;

namespace Upnp.WebServer;

/// <summary>Executes the actions of a device.</summary>
public interface ISoapActionHandler
{
    /// <summary>Executes an action.</summary>
    /// <param name="service">The last segment of the control URL.</param>
    /// <param name="request">The action call.</param>
    /// <param name="ct">The client left.</param>
    /// <exception cref="UpnpException">Sent to the client as it is. Other exceptions become error 501.</exception>
    ValueTask<SoapResponse> HandleAsync(string service, SoapRequest request, CancellationToken ct);
}

internal static class SoapEndpoint
{
    private const int MaxBytes = 64 * 1024;

    public static async Task HandleAsync(HttpContext context, ISoapActionHandler handler, string service,
        ILogger logger)
    {
        if (!RequestGuard.Allow(context, HttpMethods.Post)) return;
        // A browser cannot send this header to another origin without asking first, so without it nothing is read.
        var soapAction = context.Request.Headers["SOAPACTION"].ToString().Trim().Trim('"');
        if (soapAction.Length == 0)
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            await ReplyAsync(context, SoapSerializer.WriteFault(InvalidAction)).ConfigureAwait(false);
            return;
        }
        var body = await RequestGuard.ReadBodyAsync(context, MaxBytes).ConfigureAwait(false);

        SoapRequest request;
        try
        {
            request = SoapSerializer.ReadRequest(body);
        }
        catch (UpnpParseException)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        byte[] reply;
        try
        {
            if (soapAction != $"{request.ServiceType}#{request.ActionName}") throw InvalidAction;

            var result = await handler.HandleAsync(service, request, context.RequestAborted).ConfigureAwait(false);
            reply = SoapSerializer.WriteResponse(result);
        }
        catch (UpnpException e)
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            reply = SoapSerializer.WriteFault(e);
        }
        catch (Exception e) when (!context.RequestAborted.IsCancellationRequested)
        {
            logger.LogWarning(e, "Action {Action} failed", request.ActionName);
            UpnpDiagnostics.Report(e);
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            reply = SoapSerializer.WriteFault(new(UpnpErrorCode.ActionFailed, "Action Failed"));
        }

        await ReplyAsync(context, reply).ConfigureAwait(false);
    }

    private static UpnpException InvalidAction => new(UpnpErrorCode.InvalidAction, "Invalid Action");

    private static async Task ReplyAsync(HttpContext context, byte[] reply)
    {
        context.Response.ContentType = "text/xml; charset=\"utf-8\"";
        context.Response.ContentLength = reply.Length;
        context.Response.Headers["EXT"] = "";
        await context.Response.Body.WriteAsync(reply, context.RequestAborted).ConfigureAwait(false);
    }
}
