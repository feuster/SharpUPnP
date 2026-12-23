using System.Xml.Linq;
using static Upnp.Core.XmlGuard;

namespace Upnp.Core;

/// <summary>Reads and writes SOAP 1.1 control messages.</summary>
public static class SoapSerializer
{
    private const int MaxRequestBytes = 64 * 1024;
    private const int MaxResponseBytes = 4 * 1024 * 1024;
    private static readonly XNamespace Env = "http://schemas.xmlsoap.org/soap/envelope/";
    private static readonly XNamespace Control = "urn:schemas-upnp-org:control-1-0";

    /// <summary>Writes an action call as UTF-8.</summary>
    public static byte[] WriteRequest(SoapRequest r) => Write(Action(r.ServiceType, r.ActionName, r.Arguments));

    /// <summary>Writes an action result as UTF-8.</summary>
    public static byte[] WriteResponse(SoapResponse r) =>
        Write(Action(r.ServiceType, r.ActionName + "Response", r.Arguments));

    /// <summary>Writes a UPnPError fault as UTF-8. Send it with HTTP status 500.</summary>
    public static byte[] WriteFault(UpnpException error) => Write(new XElement(Env + "Fault",
        new XElement("faultcode", "s:Client"),
        new XElement("faultstring", "UPnPError"),
        new XElement("detail", new XElement(Control + "UPnPError",
            Optional(Control + "errorCode", error.Code.Value),
            Optional(Control + "errorDescription", error.Message)))));

    /// <summary>Parses an action call.</summary>
    /// <exception cref="UpnpParseException">The message is not usable.</exception>
    public static SoapRequest ReadRequest(ReadOnlyMemory<byte> xml)
    {
        var action = Body(xml, MaxRequestBytes);
        return new(action.Name.NamespaceName, action.Name.LocalName, Arguments(action));
    }

    /// <summary>Parses an action result.</summary>
    /// <exception cref="UpnpException">The message is a fault.</exception>
    /// <exception cref="UpnpParseException">The message is not usable.</exception>
    public static SoapResponse ReadResponse(ReadOnlyMemory<byte> xml)
    {
        var action = Body(xml, MaxResponseBytes);
        if (action.Name.LocalName == "Fault")
        {
            var error = action.Child("detail")?.Child("UPnPError")
                        ?? throw UpnpDiagnostics.Report(new UpnpParseException("SOAP fault without UPnPError."));
            throw UpnpDiagnostics.Report(new UpnpException(new(ToInt(error.Required("errorCode"))), error.Text("errorDescription") ?? ""));
        }

        const string suffix = "Response";
        var name = action.Name.LocalName;
        return name.EndsWith(suffix, StringComparison.Ordinal)
            ? new(action.Name.NamespaceName, name[..^suffix.Length], Arguments(action))
            : throw UpnpDiagnostics.Report(new UpnpParseException($"Unexpected element <{name}> in SOAP response."));
    }

    private static XElement Body(ReadOnlyMemory<byte> xml, int maxBytes) =>
        Load(xml, maxBytes).Root("Envelope").Child("Body")?.Elements().FirstOrDefault()
        ?? throw UpnpDiagnostics.Report(new UpnpParseException("SOAP message has no body content."));

    private static List<KeyValuePair<string, string>> Arguments(XElement action) =>
        action.Elements().Select(e => KeyValuePair.Create(e.Name.LocalName, ValueOf(e))).ToList();

    private static XElement Action(string serviceType, string name,
        IReadOnlyList<KeyValuePair<string, string>> arguments)
    {
        XNamespace service = serviceType;
        return new(service + name, new XAttribute(XNamespace.Xmlns + "u", serviceType),
            arguments.Select(a => new XElement(a.Key, Clean(a.Value))));
    }

    private static byte[] Write(XElement content) => ToUtf8(new XDocument(
        new XElement(Env + "Envelope",
            new XAttribute(XNamespace.Xmlns + "s", Env.NamespaceName),
            new XAttribute(Env + "encodingStyle", "http://schemas.xmlsoap.org/soap/encoding/"),
            new XElement(Env + "Body", content))));
}
