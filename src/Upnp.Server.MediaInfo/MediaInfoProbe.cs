using System.Globalization;
using System.Runtime.InteropServices;

namespace Upnp.Server;

/// <summary>Reads duration and resolution with MediaInfoLib (BSD-2-Clause,
/// https://mediaarea.net/en/MediaInfo), which has to be installed: it is not part of this package.</summary>
public sealed unsafe class MediaInfoProbe : IMediaProbe
{
    // More than any header or index needs; a damaged file must not be read without end.
    private const long MaxRead = 64 * 1024 * 1024;
    private const int Finalized = 0x08, General = 0, Video = 1, Text = 1, Name = 0;

    // The "A" functions: the others take wchar_t, whose size differs between the systems.
    private readonly delegate* unmanaged<nint> _new;
    private readonly delegate* unmanaged<nint, byte*, byte*, nint> _option;
    private readonly delegate* unmanaged<nint, void> _delete;
    private readonly delegate* unmanaged<nint, ulong, ulong, nuint> _init;
    private readonly delegate* unmanaged<nint, byte*, nuint, nuint> _continue;
    private readonly delegate* unmanaged<nint, ulong> _goTo;
    private readonly delegate* unmanaged<nint, nuint> _finalize;
    private readonly delegate* unmanaged<nint, int, nuint, byte*, int, int, nint> _get;

    private MediaInfoProbe(nint library)
    {
        nint Export(string name) => NativeLibrary.GetExport(library, "MediaInfoA_" + name);

        _new = (delegate* unmanaged<nint>)Export("New");
        _delete = (delegate* unmanaged<nint, void>)Export("Delete");
        _init = (delegate* unmanaged<nint, ulong, ulong, nuint>)Export("Open_Buffer_Init");
        _continue = (delegate* unmanaged<nint, byte*, nuint, nuint>)Export("Open_Buffer_Continue");
        _goTo = (delegate* unmanaged<nint, ulong>)Export("Open_Buffer_Continue_GoTo_Get");
        _finalize = (delegate* unmanaged<nint, nuint>)Export("Open_Buffer_Finalize");
        _get = (delegate* unmanaged<nint, int, nuint, byte*, int, int, nint>)Export("Get");

        _option = (delegate* unmanaged<nint, byte*, byte*, nint>)Export("Option");
        Identity = Marshal.PtrToStringUTF8(Option(0, "Info_Version\0"u8, "\0"u8)) ?? "MediaInfoLib";
    }

    private nint Option(nint handle, ReadOnlySpan<byte> name, ReadOnlySpan<byte> value)
    {
        fixed (byte* key = name, text = value) return _option(handle, key, text);
    }

    /// <inheritdoc/>
    public string Identity { get; }

    /// <summary>The library, or null where it is not installed.</summary>
    /// <remarks>Without a path: on Windows <c>MediaInfo.dll</c> beside the program, nowhere else; on Linux and
    /// macOS beside the program or installed in the system.</remarks>
    public static MediaInfoProbe? TryLoad(string? path = null) => TryLoad(out _, path);

    /// <summary>As <see cref="TryLoad(string?)"/>, and says why a library file that is there was not taken.</summary>
    public static MediaInfoProbe? TryLoad(out string? problem, string? path = null)
    {
        problem = null;
        foreach (var candidate in path is null ? Candidates() : [path])
        {
            nint library;
            try
            {
                // Asked for on behalf of this assembly, a bare name is also found among what a single-file
                // program unpacked; on Linux nothing else names that folder.
                library = NativeLibrary.Load(candidate, typeof(MediaInfoProbe).Assembly, null);
            }
            catch (Exception e) when (e is DllNotFoundException or BadImageFormatException)
            {
                // A name the system does not know only means that nothing is installed.
                // The loader's message often names only the last file it tried, not what is missing.
                if (File.Exists(candidate))
                    problem = $"{candidate} does not load: it is for another processor, or a library it needs is missing"
                        + (OperatingSystem.IsLinux() ? $" (see: ldd \"{candidate}\"). " : ". ") + e.Message;
                // A library unpacked from a single file has no path to look at: the loader's message has to do.
                else if (!OperatingSystem.IsWindows() && MissingDependency(e.Message) is { } needed)
                    problem = $"MediaInfoLib needs {needed}, which is missing.";
                continue;
            }
            try
            {
                return new(library);
            }
            catch (EntryPointNotFoundException e)
            {
                problem = e.Message;
                NativeLibrary.Free(library);
            }
        }
        return null;
    }

    // The library the loader could not find for another one, as dlopen words it.
    internal static string? MissingDependency(string message) => message.Split('\n')
        .Select(line => line.Split(": cannot open shared object file"))
        .Where(parts => parts.Length > 1)
        .Select(parts => parts[0].Trim())
        .FirstOrDefault(name => !name.Contains('/') && !name.Contains("mediainfo", StringComparison.OrdinalIgnoreCase));

    private static string[] Candidates()
    {
        // By full path on Windows: the search path must not decide what a service loads.
        var name = OperatingSystem.IsWindows() ? "MediaInfo.dll"
            : OperatingSystem.IsMacOS() ? "libmediainfo.0.dylib" : "libmediainfo.so.0";
        // A single-file program unpacks its libraries into a folder the runtime names here.
        var unpacked = (AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") as string ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(Path.IsPathFullyQualified);
        string[] files = [.. unpacked.Prepend(AppContext.BaseDirectory).Select(folder => Path.Combine(folder, name))];
        return OperatingSystem.IsWindows() ? files : [.. files, name];
    }

    /// <inheritdoc/>
    public MediaDetails? Probe(Stream content)
    {
        var handle = _new();
        if (handle == 0) return null;
        try
        {
            // Headers and both ends are enough here; by default a large recording is read a hundred MB deep.
            Option(handle, "ParseSpeed\0"u8, "0\0"u8);
            // Where the reading was cut short, a play time may be too short, and none is better.
            var milliseconds = Feed(handle, content) ? Number(handle, General, "Duration\0"u8) : null;
            var width = Number(handle, Video, "Width\0"u8);
            var height = Number(handle, Video, "Height\0"u8);
            return new(
                milliseconds is > 0 and < int.MaxValue ? TimeSpan.FromMilliseconds(milliseconds.Value) : null,
                width is > 0 && height is > 0
                    ? string.Create(CultureInfo.InvariantCulture, $"{width}x{height}")
                    : null);
        }
        finally
        {
            _delete(handle);
        }
    }

    // The library says where it wants to read next; -1 means just go on.
    // False where the limit was reached first.
    private bool Feed(nint handle, Stream content)
    {
        var size = (ulong)content.Length;
        var buffer = new byte[64 * 1024];
        var complete = true;
        _init(handle, size, 0);
        for (long total = 0; ;)
        {
            if (total >= MaxRead)
            {
                complete = false;
                break;
            }
            var read = content.Read(buffer);
            if (read == 0) break;
            total += read;
            nuint status;
            fixed (byte* data = buffer) status = _continue(handle, data, (nuint)read);
            if (((ulong)status & Finalized) != 0) break;
            var next = _goTo(handle);
            if (next == ulong.MaxValue) continue;
            if (next >= size) break;
            content.Position = (long)next;
            _init(handle, size, next);
        }
        _finalize(handle);
        return complete;
    }

    private double? Number(nint handle, int kind, ReadOnlySpan<byte> parameter)
    {
        // The text belongs to the library and is only copied.
        fixed (byte* name = parameter)
            return double.TryParse(Marshal.PtrToStringUTF8(_get(handle, kind, 0, name, Text, Name)),
                NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
                ? value
                : null;
    }
}
