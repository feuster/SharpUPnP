using System.Reflection;

/// <summary>What a program says about itself when it starts.</summary>
internal static class Banner
{
    public static string Line(string program)
    {
        var assembly = typeof(Banner).Assembly;
        // The build adds "+<commit>" to the version.
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            .Split('+')[0];
        var copyright = assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright;
        return $"SharpUPnP {program} {version} - {copyright}";
    }
}
