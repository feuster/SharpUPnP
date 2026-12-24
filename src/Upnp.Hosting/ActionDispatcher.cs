using Microsoft.Extensions.Logging;
using Upnp.Core;
using Upnp.WebServer;

namespace Upnp.Hosting;

/// <summary>Checks a call against the service description and runs it. One per served address.</summary>
internal sealed class ActionDispatcher(DeviceDocuments documents, Func<Uri> baseUrl, ILogger? logger = null,
    Task? ready = null) : ISoapActionHandler
{
    public async ValueTask<SoapResponse> HandleAsync(string service, SoapRequest request, CancellationToken ct)
    {
        var target = documents.Find(service, out _);
        var action = target is not null && UpnpTypes.Serves(target.ServiceType, request.ServiceType)
            ? target.Description.Actions.FirstOrDefault(a => a.Name == request.ActionName)
            : null;
        if (target is null || action is null)
            throw new UpnpException(UpnpErrorCode.InvalidAction, "Invalid Action");

        // Reading calls come several times a second while something plays.
        if (!action.Name.StartsWith("Get", StringComparison.Ordinal))
            logger?.LogDebug("SOAP {Action} on {Service}", action.Name, target.ServiceId);
        var arguments = Ordered(action, ArgumentDirection.In, request.Arguments,
            UpnpErrorCode.InvalidArgs, "Invalid Args");
        // The first calls can arrive before the server has said where it listens.
        if (ready is not null) await ready.WaitAsync(ct).ConfigureAwait(false);
        var response = await target
            .InvokeAsync(new(target.ServiceType, action.Name, arguments), baseUrl(), ct).ConfigureAwait(false);
        var missing = action.Arguments.Where(a => a.Direction == ArgumentDirection.Out
            && response.Arguments.All(v => v.Key != a.Name)).Select(a => a.Name).ToList();
        if (missing.Count > 0)
            logger?.LogWarning("{Service}#{Action} did not answer {Arguments}", target.ServiceType, action.Name,
                string.Join(", ", missing));
        // The caller expects the version it named.
        return new(request.ServiceType, action.Name,
            Ordered(action, ArgumentDirection.Out, response.Arguments, UpnpErrorCode.ActionFailed, "Action Failed"));
    }

    private static List<KeyValuePair<string, string>> Ordered(ActionDescription action, ArgumentDirection direction,
        IReadOnlyList<KeyValuePair<string, string>> values, UpnpErrorCode error, string description)
    {
        var result = new List<KeyValuePair<string, string>>();
        foreach (var argument in action.Arguments.Where(a => a.Direction == direction))
        {
            var found = values.FirstOrDefault(v => v.Key == argument.Name);
            if (found.Key is null) throw new UpnpException(error, description);
            result.Add(found);
        }
        return result;
    }
}
