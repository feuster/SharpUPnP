using System.Reflection;

/// <summary>What a program says about itself when it starts.</summary>
internal static class Banner
{
    /// <summary>The version and the commit it was built from, such as "0.1.0 (1a2b3c4-dirty)".</summary>
    public static string Version
    {
        get
        {
            // The build adds "+<commit>" to the version.
            var parts = typeof(Banner).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
                .InformationalVersion.Split('+', 2);
            return parts.Length > 1 ? $"{parts[0]} ({parts[1]})" : parts[0];
        }
    }

    public static string Copyright =>
        typeof(Banner).Assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()!.Copyright;

    public const string Website = "https://github.com/feuster/SharpUPnP";

    public static string Line(string program) => $"SharpUPnP {program} {Version} - {Copyright}";
}
