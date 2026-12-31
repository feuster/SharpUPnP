using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Upnp.Server;

/// <summary>Preview pictures kept in a folder of the server's own, with one folder in it for each media folder; the
/// media folders stay as they are. A file's name says which file, size and time it was made of, so that a changed file
/// finds none. Only names of this kind are ever touched.</summary>
internal sealed partial class PreviewStore(string? folder, IReadOnlyList<string> folders, bool save, ILogger logger,
    TimeProvider? time = null)
{
    private const int MaxSize = 4 << 20;
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(5);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly string? _folder = folder is { Length: > 0 }
        ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) : null;
    private readonly string[] _roots = [.. folders.Select(f => Path.TrimEndingDirectorySeparator(Path.GetFullPath(f)))
        .Distinct().OrderByDescending(f => f.Length)];
    private readonly Lock _counting = new();
    private (long Bytes, int Count)? _total;
    private DateTimeOffset? _failed;

    [GeneratedRegex(@"^[0-9A-F]{32}-[0-9a-f]+-[0-9a-f]+\.jpg(\.tmp)?$")]
    private static partial Regex Ours();

    [GeneratedRegex("^[0-9A-F]{32}$")]
    private static partial Regex OurFolder();

    // Replaced by tests, which cannot fill a drive.
    internal Action<string, byte[]> Write { get; set; } = File.WriteAllBytes;

    public bool Saving => save && _folder is not null;

    /// <summary>The last picture could not be written.</summary>
    public bool Failed => _failed is not null;

    /// <summary>Whether a path is the preview folder or in it.</summary>
    public bool Holds(string path) => _folder is not null && (path + Path.DirectorySeparatorChar)
        .StartsWith(_folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>Where the preview of a file is kept, as the file is now; null for a file of no media folder.</summary>
    public string? PathFor(string file)
    {
        try
        {
            var info = new FileInfo(file);
            return _folder is not null && Root(info.FullName) is { } root
                ? Path.Combine(_folder, Hash(root), Name(root, info.FullName, info.Length, info.LastWriteTimeUtc))
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public byte[]? Find(string path)
    {
        try
        {
            var file = new FileInfo(path);
            // A link could lead anywhere.
            if (!file.Exists || file.Length is 0 or > MaxSize || file.LinkTarget is not null
                || file.Directory!.LinkTarget is not null) return null;
            return File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Writes a picture. Without the rights or the space for it nothing is kept, and nothing is tried for a
    /// while.</summary>
    public void Save(string path, byte[] picture)
    {
        if (!Saving || File.Exists(path) || _failed is { } when && _time.GetUtcNow() - when < RetryAfter) return;
        var partial = path + ".tmp";
        try
        {
            var directory = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (directory.LinkTarget is not null) return;
            // One at a time: two requests for one picture would meet in the same file.
            lock (_counting)
            {
                if (!File.Exists(path))
                {
                    Write(partial, picture);
                    File.Move(partial, path, overwrite: true);
                    if (_total is { } total) _total = (total.Bytes + picture.Length, total.Count + 1);
                }
            }
            _failed = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (_failed is null) logger.LogWarning(e, "Previews cannot be saved as {Path}", path);
            _failed = _time.GetUtcNow();
            Delete(partial);
        }
    }

    public (long Bytes, int Count) Total()
    {
        lock (_counting)
        {
            if (_total is { } known) return known;
            long bytes = 0;
            var count = 0;
            foreach (var file in Folders().SelectMany(Files))
            {
                try { bytes += file.Length; }
                catch (IOException) { continue; }
                count++;
            }
            _total = (bytes, count);
            return (bytes, count);
        }
    }

    /// <summary>After a scan that ran to its end: removes what belongs to no file of it any more. The pictures of a
    /// media folder the scan could not list are left alone, those of one that is none any more are removed.</summary>
    public void Clean(Snapshot snapshot)
    {
        // Also where someone removed a folder by hand: counted anew when asked.
        lock (_counting) _total = null;
        var there = Folders().ToList();
        if (there.Count == 0) return;
        var listed = snapshot.Folders.Values.Select(Path.TrimEndingDirectorySeparator).ToHashSet(StringComparer.Ordinal);
        var roots = _roots.ToDictionary(Hash, listed.Contains);
        var wanted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (file, (size, written, _)) in snapshot.Files)
            if (Root(file) is { } root) wanted.Add(Path.Combine(_folder!, Hash(root), Name(root, file, size, written)));
        foreach (var directory in there)
        {
            var configured = roots.TryGetValue(Path.GetFileName(directory), out var scanned);
            if (configured && !scanned) continue;
            foreach (var file in Files(directory).Where(f => !wanted.Contains(f.FullName))) Delete(file.FullName);
            if (!configured) Remove(directory);
        }
    }

    /// <summary>False when something could not be removed.</summary>
    public bool DeleteAll()
    {
        var all = true;
        foreach (var directory in Folders().ToList())
        {
            foreach (var file in Files(directory).ToList()) all &= Delete(file.FullName);
            Remove(directory);
        }
        lock (_counting) _total = null;
        _failed = null;
        return all;
    }

    // The folders of media folders in the preview folder.
    private IEnumerable<string> Folders()
    {
        try
        {
            return _folder is not null && Directory.Exists(_folder)
                ? [.. Directory.EnumerateDirectories(_folder).Where(d => OurFolder().IsMatch(Path.GetFileName(d)))] : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private void Remove(string directory)
    {
        try
        {
            if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(e, "{Folder} stays", directory);
        }
    }

    private static IEnumerable<FileInfo> Files(string directory)
    {
        try
        {
            var folder = new DirectoryInfo(directory);
            return folder.Exists && folder.LinkTarget is null
                ? [.. folder.EnumerateFiles().Where(f => Ours().IsMatch(f.Name))] : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private bool Delete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(e, "{Path} cannot be deleted", path);
            return false;
        }
    }

    private string? Root(string file) => _roots.FirstOrDefault(r => file.StartsWith(
        Path.EndsInDirectorySeparator(r) ? r : r + Path.DirectorySeparatorChar, StringComparison.Ordinal));

    private static string Name(string root, string file, long size, DateTime written) =>
        $"{Hash(Path.GetRelativePath(root, file))}-{size:x}-{written.Ticks:x}.jpg";

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 16);
}
