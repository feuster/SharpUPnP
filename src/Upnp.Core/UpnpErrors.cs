namespace Upnp.Core;

/// <summary>A UPnP error code. Codes 700 and above mean different things per service.</summary>
/// <param name="Value">The number on the wire.</param>
public readonly record struct UpnpErrorCode(int Value)
{
    /// <summary>Unknown action.</summary>
    public static UpnpErrorCode InvalidAction => new(401);
    /// <summary>Wrong or missing arguments.</summary>
    public static UpnpErrorCode InvalidArgs => new(402);
    /// <summary>The action failed.</summary>
    public static UpnpErrorCode ActionFailed => new(501);
    /// <summary>Argument value invalid.</summary>
    public static UpnpErrorCode ArgumentValueInvalid => new(600);
    /// <summary>Argument value out of range.</summary>
    public static UpnpErrorCode ArgumentValueOutOfRange => new(601);
    /// <summary>Optional action not implemented.</summary>
    public static UpnpErrorCode OptionalActionNotImplemented => new(602);
    /// <summary>ContentDirectory: no such object.</summary>
    public static UpnpErrorCode NoSuchObject => new(701);
    /// <summary>AVTransport: transition not available.</summary>
    public static UpnpErrorCode TransitionNotAvailable => new(701);
}

/// <summary>A UPnP action error, sent or received as a SOAP fault.</summary>
public class UpnpException(UpnpErrorCode code, string description) : Exception(description)
{
    /// <summary>The error code.</summary>
    public UpnpErrorCode Code { get; } = code;
}
