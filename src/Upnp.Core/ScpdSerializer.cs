using System.Xml.Linq;
using static Upnp.Core.XmlGuard;

namespace Upnp.Core;

/// <summary>Reads and writes service descriptions (SCPD).</summary>
public static class ScpdSerializer
{
    private const int MaxBytes = 512 * 1024;
    private static readonly XNamespace Ns = "urn:schemas-upnp-org:service-1-0";

    /// <summary>Parses a service description.</summary>
    /// <exception cref="UpnpParseException">The document is not usable.</exception>
    public static ServiceDescription Read(ReadOnlyMemory<byte> xml)
    {
        var root = Load(xml, MaxBytes).Root("scpd");
        // One broken entry must not make the whole service unusable.
        var actions = (root.Child("actionList")?.Children("action") ?? [])
            .Select(a => Try(() => new ActionDescription(a.Required("name"),
                (a.Child("argumentList")?.Children("argument") ?? [])
                    .Select(x => new ArgumentDescription(x.Required("name"), Direction(x.Required("direction")),
                        x.Required("relatedStateVariable")))
                    .ToList())))
            .OfType<ActionDescription>()
            .ToList();
        var variables = (root.Child("serviceStateTable")?.Children("stateVariable") ?? [])
            .Select(v => Try(() => ReadVariable(v)))
            .OfType<StateVariable>()
            .ToList();
        return new(actions, variables);
    }

    private static T? Try<T>(Func<T> read) where T : class
    {
        try
        {
            return read();
        }
        catch (UpnpParseException)
        {
            return null;
        }
    }

    private static ArgumentDirection Direction(string text) =>
        text.Equals("out", StringComparison.OrdinalIgnoreCase) ? ArgumentDirection.Out
        : text.Equals("in", StringComparison.OrdinalIgnoreCase) ? ArgumentDirection.In
        : throw UpnpDiagnostics.Report(new UpnpParseException($"Unknown argument direction '{text}'."));

    private static StateVariable ReadVariable(XElement v)
    {
        var range = v.Child("allowedValueRange");
        return new(v.Required("name"), v.Required("dataType"),
            !string.Equals(v.Attribute("sendEvents")?.Value.Trim(), "no", StringComparison.OrdinalIgnoreCase),
            v.Text("defaultValue"),
            (v.Child("allowedValueList")?.Children("allowedValue") ?? []).Select(x => x.Value.Trim()).ToList(),
            range?.Text("minimum") is { } minimum && range.Text("maximum") is { } maximum
                ? new(minimum, maximum, range.Text("step"))
                : null);
    }

    /// <summary>Writes a service description as UTF-8.</summary>
    public static byte[] Write(ServiceDescription description) => ToUtf8(new XDocument(
        new XElement(Ns + "scpd",
            new XElement(Ns + "specVersion", new XElement(Ns + "major", 1), new XElement(Ns + "minor", 1)),
            new XElement(Ns + "actionList", description.Actions.Select(a => new XElement(Ns + "action",
                Optional(Ns + "name", a.Name),
                a.Arguments.Count == 0 ? null : new XElement(Ns + "argumentList",
                    a.Arguments.Select(x => new XElement(Ns + "argument",
                        Optional(Ns + "name", x.Name),
                        Optional(Ns + "direction", x.Direction == ArgumentDirection.In ? "in" : "out"),
                        Optional(Ns + "relatedStateVariable", x.RelatedStateVariable))))))),
            new XElement(Ns + "serviceStateTable", description.StateVariables.Select(v => new XElement(Ns + "stateVariable",
                new XAttribute("sendEvents", v.SendEvents ? "yes" : "no"),
                Optional(Ns + "name", v.Name),
                Optional(Ns + "dataType", v.DataType),
                Optional(Ns + "defaultValue", v.DefaultValue),
                v.AllowedValues.Count == 0 ? null : new XElement(Ns + "allowedValueList",
                    v.AllowedValues.Select(x => Optional(Ns + "allowedValue", x))),
                v.Range is not { } r ? null : new XElement(Ns + "allowedValueRange",
                    Optional(Ns + "minimum", r.Minimum),
                    Optional(Ns + "maximum", r.Maximum),
                    Optional(Ns + "step", r.Step))))))));
}
