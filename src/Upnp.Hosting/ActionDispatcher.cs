using Upnp.Core;
using Upnp.WebServer;

namespace Upnp.Hosting;

/// <summary>Checks a call against the service description and runs it. One per served address.</summary>
internal sealed class ActionDispatcher(DeviceDocuments documents, Func<Uri> baseUrl) : ISoapActionHandler
{
    public async ValueTask<SoapResponse> HandleAsync(string service, SoapRequest request, CancellationToken ct)
    {
        var target = documents.Find(service, out _);
        var action = target?.ServiceType == request.ServiceType
            ? target.Description.Actions.FirstOrDefault(a => a.Name == request.ActionName)
            : null;
        if (target is null || action is null)
            throw new UpnpException(UpnpErrorCode.InvalidAction, "Invalid Action");

        var arguments = Ordered(action, ArgumentDirection.In, request.Arguments,
            UpnpErrorCode.InvalidArgs, "Invalid Args");
        var response = await target
            .InvokeAsync(new(target.ServiceType, action.Name, arguments), baseUrl(), ct).ConfigureAwait(false);
        return new(target.ServiceType, action.Name,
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
