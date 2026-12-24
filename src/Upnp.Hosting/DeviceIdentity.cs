using Upnp.Core;

namespace Upnp.Hosting;

/// <summary>Keeps the unique device name of a hosted device across restarts.</summary>
public static class DeviceIdentity
{
    /// <summary>Reads the UDN stored under a name, or generates and stores one.</summary>
    /// <param name="name">Which device of this user, used as the file name.</param>
    /// <param name="directory">Where to keep it; by default the user's application data.</param>
    /// <exception cref="ArgumentException">The name is not a plain file name.</exception>
    /// <exception cref="IOException">The file cannot be read or written.</exception>
    public static UniqueDeviceName LoadOrCreate(string name, string? directory = null)
    {
        if (name is "" or "." or ".." || name.AsSpan().IndexOfAny('/', '\\') >= 0
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("The name must be a plain file name.", nameof(name));
        directory ??= DefaultDirectory;
        try
        {
            return LoadOrCreateIn(directory, Path.Combine(directory, name + ".udn"));
        }
        catch (UnauthorizedAccessException e)
        {
            throw new IOException(e.Message, e);
        }
    }

    private static UniqueDeviceName LoadOrCreateIn(string directory, string path)
    {
        if (Read(path) is { } stored) return stored;

        Directory.CreateDirectory(directory);
        var udn = new UniqueDeviceName($"uuid:{Guid.NewGuid()}");
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(temporary, udn.Value);
        try
        {
            File.Move(temporary, path);
        }
        catch (IOException) when (File.Exists(path))
        {
            // Another process was first, or the old content is unusable.
            if (Read(path) is { } other)
            {
                File.Delete(temporary);
                return other;
            }
            File.Move(temporary, path, overwrite: true);
        }
        return udn;
    }

    // Only a missing file or bad content gives a new identity; a file that cannot be read now is an error.
    private static UniqueDeviceName? Read(string path)
    {
        if (!File.Exists(path)) return null;
        var text = File.ReadAllText(path).Trim();
        return text.StartsWith("uuid:", StringComparison.Ordinal) && Guid.TryParse(text.AsSpan("uuid:".Length), out _)
            ? new UniqueDeviceName(text)
            : null;
    }

    /// <summary>Where devices keep their state when no directory is given: the user's application data.</summary>
    /// <exception cref="IOException">The system has no such folder.</exception>
    public static string DefaultDirectory
    {
        get
        {
            var data = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.DoNotVerify);
            return data.Length > 0
                ? Path.Combine(data, "SharpUPnP")
                : throw new IOException("There is no application data folder; pass a directory.");
        }
    }
}
