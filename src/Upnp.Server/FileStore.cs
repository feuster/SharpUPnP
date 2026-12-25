using Microsoft.Extensions.Logging;

namespace Upnp.Server;

internal enum FileResult { Ok, Exists, NotFound, BadName, BadType, NoSpace, Busy, Denied, NotEmpty, Incomplete }

/// <summary>Every change to the media folders goes through here, from the web page and from FTP alike: nothing
/// leaves a share, only what the server shows is taken, and nothing is overwritten.</summary>
internal sealed class FileStore
{
    internal const string UploadSuffix = ".sharpupnp-upload";
    private const int MaxName = 200;
    private const long Reserve = 100L * 1024 * 1024;
    private static readonly TimeSpan Stale = TimeSpan.FromDays(1);

    private readonly ILogger _logger;
    private readonly Action<string> _changed;
    private readonly SemaphoreSlim _uploads = new(3, 3);

    public FileStore(IEnumerable<string> folders, Action<string> changed, ILogger logger)
    {
        (_changed, _logger) = (changed, logger);
        var shares = new Dictionary<string, string>(Names);
        foreach (var root in folders.Select(Path.GetFullPath).Distinct())
        {
            var name = new DirectoryInfo(root).Name.Trim(Path.DirectorySeparatorChar, ':', '/');
            if (name.Length == 0) name = "share";
            var unique = name;
            for (var i = 2; shares.ContainsKey(unique); i++) unique = $"{name} ({i})";
            shares[unique] = root;
        }
        Shares = shares;
    }

    private static StringComparer Names =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>The media folders by the names a client sees.</summary>
    public IReadOnlyDictionary<string, string> Shares { get; }

    /// <summary>"/a/b/../c" with the dots resolved; nothing leads above "/".</summary>
    public static string Normalize(string current, string path)
    {
        var parts = new List<string>();
        foreach (var part in (path.StartsWith('/') ? path : current + "/" + path).Split('/'))
        {
            if (part == "..")
            {
                if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
            }
            else if (part is not ("" or ".")) parts.Add(part);
        }
        return "/" + string.Join('/', parts);
    }

    /// <summary>The folder or file behind a normalized path below "/". Each level is looked up in the folder
    /// above it, so that short names, streams and links lead nowhere.</summary>
    public FileSystemInfo? Find(string path)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !Shares.TryGetValue(parts[0], out var root)) return null;
        FileSystemInfo found = new DirectoryInfo(root);
        foreach (var part in parts.Skip(1))
        {
            if (found is not DirectoryInfo folder) return null;
            var next = List(folder).FirstOrDefault(e => Names.Equals(e.Name, part));
            if (next is null) return null;
            found = next;
        }
        return found.Exists ? found : null;
    }

    /// <summary>What a client may see of a folder: what the server would show.</summary>
    public IEnumerable<FileSystemInfo> List(DirectoryInfo folder)
    {
        try
        {
            return [.. folder.EnumerateFileSystemInfos().Where(e => !FolderScanner.Skipped(e)
                && !e.Name.StartsWith('.') && (e is DirectoryInfo || Shown(e.Name)))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(e, "Folder {Folder} cannot be read", folder.FullName);
            return [];
        }
    }

    public static bool Shown(string name) => Playlists.IsPlaylist(name) || MediaFormats.TryGet(name, out _);

    /// <summary>Whether a name is one for a single file or folder on every system.</summary>
    public static bool IsName(string name)
    {
        if (name.Length is 0 or > MaxName || name[0] == '.' || name[^1] is '.' or ' '
            || name.Any(c => char.IsControl(c) || "\\/:*?\"<>|".Contains(c)))
            return false;
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$")
            && !(stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal)
                || stem.StartsWith("LPT", StringComparison.Ordinal)) && !char.IsAsciiLetter(stem[3]));
    }

    /// <summary>Whether a folder lies in a share, with no link on the way there.</summary>
    public bool IsShared(string folder)
    {
        try
        {
            for (var entry = new DirectoryInfo(folder); entry is not null; entry = entry.Parent)
            {
                if (!entry.Exists) return false;
                if (IsRoot(entry.FullName)) return true;
                if (FolderScanner.Skipped(entry)) return false;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return false;
    }

    private bool IsRoot(string folder) => Shares.Values.Any(r => Names.Equals(
        r.TrimEnd(Path.DirectorySeparatorChar), folder.TrimEnd(Path.DirectorySeparatorChar)));

    /// <summary>Writes a new file. It appears under its name only when it is complete.</summary>
    /// <param name="folder">A folder of a share.</param>
    /// <param name="name">The name of the file.</param>
    /// <param name="content">Its bytes.</param>
    /// <param name="length">How many there have to be; null when the sender does not say.</param>
    /// <param name="ct">The client left.</param>
    public async Task<FileResult> SaveAsync(string folder, string name, Stream content, long? length,
        CancellationToken ct)
    {
        if (!IsName(name)) return FileResult.BadName;
        if (!Shown(name)) return FileResult.BadType;
        if (!IsShared(folder)) return FileResult.NotFound;
        var target = Path.Combine(folder, name);
        if (Path.Exists(target)) return FileResult.Exists;
        if (!await _uploads.WaitAsync(0, ct).ConfigureAwait(false)) return FileResult.Busy;
        string? part = null;
        try
        {
            if (Free(folder) - (length ?? 0) < Reserve) return FileResult.NoSpace;
            RemoveStale(folder);
            part = Path.Combine(folder, "." + Guid.NewGuid().ToString("N") + UploadSuffix);
            long written = 0, checkedAt = 0;
            var file = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, true);
            await using (file.ConfigureAwait(false))
            {
                var buffer = new byte[128 * 1024];
                int read;
                while ((read = await content.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    written += read;
                    if (written - checkedAt < 64 * 1024 * 1024) continue;
                    checkedAt = written;
                    if (Free(folder) < Reserve) return FileResult.NoSpace;
                }
            }
            if (length is { } expected && written != expected) return FileResult.Incomplete;
            // The folder may have been replaced while the file was on its way.
            if (!IsShared(folder)) return FileResult.NotFound;
            if (Path.Exists(target)) return FileResult.Exists;
            File.Move(part, target, overwrite: false);
            _logger.LogInformation("{Path} was added", target);
            _changed(folder);
            return FileResult.Ok;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(e, "{Path} was not stored", target);
            return FileResult.Denied;
        }
        finally
        {
            if (part is not null) TryDelete(part);
            _uploads.Release();
        }
    }

    public FileResult Delete(string path) => Change(Path.GetDirectoryName(path), () =>
    {
        var file = new FileInfo(path);
        if (!file.Exists || FolderScanner.Skipped(file) || !Shown(file.Name)) return FileResult.NotFound;
        file.Delete();
        _logger.LogInformation("{Path} was deleted", path);
        return FileResult.Ok;
    });

    public FileResult CreateFolder(string parent, string name) => !IsName(name) ? FileResult.BadName
        : Change(parent, () =>
        {
            var path = Path.Combine(parent, name);
            if (Path.Exists(path)) return FileResult.Exists;
            Directory.CreateDirectory(path);
            return FileResult.Ok;
        });

    /// <summary>Removes an empty folder; a share stays.</summary>
    public FileResult RemoveFolder(string path) => IsRoot(path) ? FileResult.Denied
        : Change(Path.GetDirectoryName(path), () =>
        {
            if (!IsShared(path)) return FileResult.NotFound;
            // Also what a client is not shown counts: it would be lost unseen.
            if (Directory.EnumerateFileSystemEntries(path).Any()) return FileResult.NotEmpty;
            Directory.Delete(path, recursive: false);
            return FileResult.Ok;
        });

    private FileResult Change(string? folder, Func<FileResult> change)
    {
        try
        {
            if (folder is null || !IsShared(folder)) return FileResult.NotFound;
            var result = change();
            if (result == FileResult.Ok) _changed(folder);
            return result;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(e, "{Folder} cannot be changed", folder);
            return FileResult.Denied;
        }
    }

    private static long Free(string folder)
    {
        try
        {
            // A share of another computer has no drive to ask.
            return new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(folder)! : folder).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return long.MaxValue;
        }
    }

    // Left behind when the server was ended during an upload.
    private static void RemoveStale(string folder)
    {
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles(".*" + UploadSuffix))
            if (DateTime.UtcNow - file.LastWriteTimeUtc > Stale) TryDelete(file.FullName);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
