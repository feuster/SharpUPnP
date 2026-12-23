namespace Upnp.Core;

/// <summary>A parsed service description (SCPD).</summary>
/// <param name="Actions">Actions of the service.</param>
/// <param name="StateVariables">State variables of the service.</param>
public sealed record ServiceDescription(IReadOnlyList<ActionDescription> Actions,
    IReadOnlyList<StateVariable> StateVariables);

/// <summary>One action.</summary>
/// <param name="Name">Action name.</param>
/// <param name="Arguments">Arguments in wire order.</param>
public sealed record ActionDescription(string Name, IReadOnlyList<ArgumentDescription> Arguments);

/// <summary>One action argument.</summary>
/// <param name="Name">Argument name.</param>
/// <param name="Direction">In or out.</param>
/// <param name="RelatedStateVariable">State variable that defines the type.</param>
public sealed record ArgumentDescription(string Name, ArgumentDirection Direction, string RelatedStateVariable);

/// <summary>Direction of an argument.</summary>
public enum ArgumentDirection
{
    /// <summary>Sent by the control point.</summary>
    In,
    /// <summary>Returned by the device.</summary>
    Out,
}

/// <summary>One state variable.</summary>
/// <param name="Name">Variable name.</param>
/// <param name="DataType">UPnP data type.</param>
/// <param name="SendEvents">Whether changes are evented.</param>
/// <param name="DefaultValue">Default value.</param>
/// <param name="AllowedValues">Allowed strings, empty when unrestricted.</param>
/// <param name="Range">Allowed numeric range.</param>
public sealed record StateVariable(string Name, string DataType, bool SendEvents, string? DefaultValue,
    IReadOnlyList<string> AllowedValues, AllowedValueRange? Range);

/// <summary>Numeric limits of a state variable, as written on the wire.</summary>
/// <param name="Minimum">Lowest value.</param>
/// <param name="Maximum">Highest value.</param>
/// <param name="Step">Step width.</param>
public sealed record AllowedValueRange(string Minimum, string Maximum, string? Step);
