namespace Upnp.Core;

/// <summary>A SOAP action call.</summary>
/// <param name="ServiceType">Service type URN.</param>
/// <param name="ActionName">Action name.</param>
/// <param name="Arguments">In arguments, in wire order.</param>
public sealed record SoapRequest(string ServiceType, string ActionName,
    IReadOnlyList<KeyValuePair<string, string>> Arguments);

/// <summary>A successful SOAP action result.</summary>
/// <param name="ServiceType">Service type URN.</param>
/// <param name="ActionName">Action name, without "Response".</param>
/// <param name="Arguments">Out arguments, in wire order.</param>
public sealed record SoapResponse(string ServiceType, string ActionName,
    IReadOnlyList<KeyValuePair<string, string>> Arguments);
