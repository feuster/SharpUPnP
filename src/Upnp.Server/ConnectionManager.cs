using Upnp.Core;

namespace Upnp.Server;

/// <summary>ConnectionManager:1 of a source: the one connection 0, and what can be delivered.</summary>
internal sealed class ConnectionManager(IContentLibrary library) : IUpnpService
{
    public string ServiceType => "urn:schemas-upnp-org:service:ConnectionManager:1";
    public string ServiceId => "urn:upnp-org:serviceId:ConnectionManager";

    // Nothing here changes while the server runs.
    public event EventHandler<StateChangedEventArgs>? StateChanged { add { } remove { } }

    public ServiceDescription Description { get; } = new(
        [
            new("GetProtocolInfo", [Out("Source", "SourceProtocolInfo"), Out("Sink", "SinkProtocolInfo")]),
            new("GetCurrentConnectionIDs", [Out("ConnectionIDs", "CurrentConnectionIDs")]),
            new("GetCurrentConnectionInfo",
            [
                new("ConnectionID", ArgumentDirection.In, "A_ARG_TYPE_ConnectionID"),
                Out("RcsID", "A_ARG_TYPE_RcsID"), Out("AVTransportID", "A_ARG_TYPE_AVTransportID"),
                Out("ProtocolInfo", "A_ARG_TYPE_ProtocolInfo"),
                Out("PeerConnectionManager", "A_ARG_TYPE_ConnectionManager"),
                Out("PeerConnectionID", "A_ARG_TYPE_ConnectionID"), Out("Direction", "A_ARG_TYPE_Direction"),
                Out("Status", "A_ARG_TYPE_ConnectionStatus"),
            ]),
        ],
        [
            Variable("SourceProtocolInfo", "string", evented: true),
            Variable("SinkProtocolInfo", "string", evented: true),
            Variable("CurrentConnectionIDs", "string", evented: true),
            new("A_ARG_TYPE_ConnectionStatus", "string", false, null,
                ["OK", "ContentFormatMismatch", "InsufficientBandwidth", "UnreliableChannel", "Unknown"], null),
            Variable("A_ARG_TYPE_ConnectionManager", "string"),
            new("A_ARG_TYPE_Direction", "string", false, null, ["Input", "Output"], null),
            Variable("A_ARG_TYPE_ProtocolInfo", "string"), Variable("A_ARG_TYPE_ConnectionID", "i4"),
            Variable("A_ARG_TYPE_AVTransportID", "i4"), Variable("A_ARG_TYPE_RcsID", "i4"),
        ]);

    public IReadOnlyDictionary<string, string> GetEventedState() => new Dictionary<string, string>
    {
        ["SourceProtocolInfo"] = string.Join(',', library.MimeTypes.Select(m => $"http-get:*:{m}:*")),
        ["SinkProtocolInfo"] = "",
        ["CurrentConnectionIDs"] = "0",
    };

    public ValueTask<SoapResponse> InvokeAsync(SoapRequest request, Uri baseUrl, CancellationToken ct)
    {
        IReadOnlyList<KeyValuePair<string, string>> result = request.ActionName switch
        {
            "GetProtocolInfo" =>
                [new("Source", GetEventedState()["SourceProtocolInfo"]), new("Sink", "")],
            "GetCurrentConnectionIDs" => [new("ConnectionIDs", "0")],
            "GetCurrentConnectionInfo" => request.Arguments.Any(a => a is { Key: "ConnectionID", Value: "0" })
                ?
                [
                    new("RcsID", "-1"), new("AVTransportID", "-1"), new("ProtocolInfo", ""),
                    new("PeerConnectionManager", ""), new("PeerConnectionID", "-1"), new("Direction", "Output"),
                    new("Status", "Unknown"),
                ]
                : throw new UpnpException(new(706), "Invalid connection reference"),
            _ => throw new UpnpException(UpnpErrorCode.InvalidAction, "Invalid Action"),
        };
        return ValueTask.FromResult(new SoapResponse(request.ServiceType, request.ActionName, result));
    }

    private static ArgumentDescription Out(string name, string variable) => new(name, ArgumentDirection.Out, variable);

    private static StateVariable Variable(string name, string type, bool evented = false) =>
        new(name, type, evented, null, [], null);
}
