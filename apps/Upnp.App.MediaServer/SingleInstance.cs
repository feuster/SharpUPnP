namespace Upnp.App.MediaServer;

/// <summary>One server per computer: two would share the state folder and offer the same files twice.</summary>
internal static class SingleInstance
{
    // Global: the service runs in a session of its own.
    public const string Name = @"Global\SharpUPnP.MediaServer";

    /// <summary>Held until it is disposed or the process ends. Null when another one holds it.</summary>
    public static IDisposable? Take(string name = Name)
    {
        try
        {
            var mutex = new Mutex(false, name, out var first);
            if (first) return mutex;
            mutex.Dispose();
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            // It is there, made by another account.
            return null;
        }
    }
}
