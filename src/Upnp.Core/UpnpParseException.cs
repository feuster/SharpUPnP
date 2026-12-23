namespace Upnp.Core;

/// <summary>A received document is not usable: bad XML, a DTD, too large, or a required field is missing.</summary>
public sealed class UpnpParseException(string message, Exception? inner = null) : Exception(message, inner);
