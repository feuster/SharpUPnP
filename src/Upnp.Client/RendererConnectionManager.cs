using Upnp.Core;
using static Upnp.Client.ServiceCalls;

namespace Upnp.Client;

/// <summary>ConnectionManager:1 of a sink: the one connection 0, and what the backend can play.</summary>
internal sealed class RendererConnectionManager(IReadOnlyList<ProtocolInfo> protocols) : IUpnpService
{
    private readonly string _sink = string.Join(',', protocols);

    public string ServiceType => "urn:schemas-upnp-org:service:ConnectionManager:1";
    public string ServiceId => "urn:upnp-org:serviceId:ConnectionManager";

    // Nothing here changes while the renderer runs.
    public event EventHandler<StateChangedEventArgs>? StateChanged { add { } remove { } }

    public ServiceDescription Description { get; } = new(
        [
            new("GetProtocolInfo", [Out("Source", "SourceProtocolInfo"), Out("Sink", "SinkProtocolInfo")]),
            new("GetCurrentConnectionIDs", [Out("ConnectionIDs", "CurrentConnectionIDs")]),
            new("GetCurrentConnectionInfo",
            [
                In("ConnectionID", "A_ARG_TYPE_ConnectionID"),
                Out("RcsID", "A_ARG_TYPE_RcsID"), Out("AVTransportID", "A_ARG_TYPE_AVTransportID"),
                Out("ProtocolInfo", "A_ARG_TYPE_ProtocolInfo"),
                Out("PeerConnectionManager", "A_ARG_TYPE_ConnectionManager"),
                Out("PeerConnectionID", "A_ARG_TYPE_ConnectionID"), Out("Direction", "A_ARG_TYPE_Direction"),
                Out("Status", "A_ARG_TYPE_ConnectionStatus"),
            ]),
        ],
        [
            new("SourceProtocolInfo", "string", true, null, [], null),
            new("SinkProtocolInfo", "string", true, null, [], null),
            new("CurrentConnectionIDs", "string", true, null, [], null),
            Variable("A_ARG_TYPE_ConnectionStatus", "OK", "ContentFormatMismatch", "InsufficientBandwidth",
                "UnreliableChannel", "Unknown"),
            Variable("A_ARG_TYPE_ConnectionManager"),
            Variable("A_ARG_TYPE_Direction", "Input", "Output"),
            Variable("A_ARG_TYPE_ProtocolInfo"), Number("A_ARG_TYPE_ConnectionID", "i4"),
            Number("A_ARG_TYPE_AVTransportID", "i4"), Number("A_ARG_TYPE_RcsID", "i4"),
        ]);

    public IReadOnlyDictionary<string, string> GetEventedState() => new Dictionary<string, string>
    {
        ["SourceProtocolInfo"] = "",
        ["SinkProtocolInfo"] = _sink,
        ["CurrentConnectionIDs"] = "0",
    };

    public ValueTask<SoapResponse> InvokeAsync(SoapRequest request, Uri baseUrl, CancellationToken ct)
    {
        IReadOnlyList<KeyValuePair<string, string>> result = request.ActionName switch
        {
            "GetProtocolInfo" => [new("Source", ""), new("Sink", _sink)],
            "GetCurrentConnectionIDs" => [new("ConnectionIDs", "0")],
            "GetCurrentConnectionInfo" => Argument(request, "ConnectionID") == "0"
                ?
                [
                    new("RcsID", "0"), new("AVTransportID", "0"), new("ProtocolInfo", ""),
                    new("PeerConnectionManager", ""), new("PeerConnectionID", "-1"), new("Direction", "Input"),
                    new("Status", "Unknown"),
                ]
                : throw new UpnpException(new(706), "Invalid connection reference"),
            _ => throw new UpnpException(UpnpErrorCode.InvalidAction, "Invalid Action"),
        };
        return ValueTask.FromResult(new SoapResponse(request.ServiceType, request.ActionName, result));
    }
}
