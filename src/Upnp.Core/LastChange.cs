namespace Upnp.Core;

/// <summary>Which service a LastChange value belongs to.</summary>
public enum LastChangeKind
{
    /// <summary>AVTransport.</summary>
    AvTransport,
    /// <summary>RenderingControl.</summary>
    RenderingControl,
}

/// <summary>The content of a LastChange state variable.</summary>
/// <param name="Kind">The service.</param>
/// <param name="Variables">Changed variables.</param>
public sealed record LastChange(LastChangeKind Kind, IReadOnlyList<LastChangeVariable> Variables);

/// <summary>One changed variable.</summary>
/// <param name="Name">Variable name.</param>
/// <param name="Value">New value.</param>
/// <param name="InstanceId">Service instance.</param>
/// <param name="Channel">Audio channel, for volume and mute.</param>
public sealed record LastChangeVariable(string Name, string Value, uint InstanceId = 0, string? Channel = null);
