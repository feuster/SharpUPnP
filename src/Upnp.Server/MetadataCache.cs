using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace Upnp.Server;

/// <summary>What one file said about itself, and which state of the file said it.</summary>
internal sealed record CachedFile(string Path, long Size, DateTime Written, MediaMetadata Metadata);

// Raise Version whenever the metadata is read differently, or old answers live on.
internal sealed record CacheContent(int Version, List<CachedFile> Files, string? Probe = null);

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault)]
[JsonSerializable(typeof(CacheContent))]
internal sealed partial class CacheJson : JsonSerializerContext;

/// <summary>Keeps metadata across restarts in a JSON file. Losing the file costs only time.</summary>
internal sealed class MetadataCache(string file, ILogger logger, string? probe = null)
{
    private const int Version = 3;

    private Dictionary<string, CachedFile> _files = new(StringComparer.Ordinal);
    private bool _loaded, _unsaved;
    private long _saved;

    // One name, so that a kill while saving cannot pile files up.
    private string Temporary => file + ".tmp";

    /// <summary>Called when a scan starts.</summary>
    public void Load()
    {
        _saved = Stopwatch.GetTimestamp();
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!File.Exists(file)) return;
            using var stream = File.OpenRead(file);
            var content = JsonSerializer.Deserialize(stream, CacheJson.Default.CacheContent);
            // Another probe, or none any more, finds other details.
            if (content?.Version != Version || content.Probe != probe) return;
            _files = content.Files.ToDictionary(f => f.Path, StringComparer.Ordinal);
            // Left by a kill while saving.
            File.Delete(Temporary);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "The metadata cache {File} is not used", file);
        }
    }

    public MediaMetadata? Find(string path, long size, DateTime written) =>
        _files.TryGetValue(path, out var known) && known.Size == size && known.Written == written
            ? known.Metadata
            : null;

    /// <summary>Notes a file a running scan has read, and writes now and then. Nothing is removed: the scan
    /// has not seen everything yet.</summary>
    public void Add(CachedFile read, TimeSpan saveEvery)
    {
        _files[read.Path] = read;
        _unsaved = true;
        if (Stopwatch.GetElapsedTime(_saved) >= saveEvery) Save();
    }

    /// <summary>Writes what is not written yet.</summary>
    public void Flush()
    {
        if (_unsaved) Save();
    }

    /// <summary>Takes over what a scan found and writes it, if that changed anything.</summary>
    public void Update(Snapshot scan, IReadOnlyList<string> roots)
    {
        var next = scan.Files.Where(f => !f.Value.Metadata.Failed).ToDictionary(f => f.Key,
            f => new CachedFile(f.Key, f.Value.Size, f.Value.Written, f.Value.Metadata), StringComparer.Ordinal);
        // A folder without any file may be a disk that is not mounted yet: what is known of it stays.
        var silent = roots.Select(r => System.IO.Path.GetFullPath(r))
            .Select(r => System.IO.Path.EndsInDirectorySeparator(r) ? r : r + System.IO.Path.DirectorySeparatorChar)
            .Where(r => !scan.Files.Keys.Any(k => k.StartsWith(r, StringComparison.Ordinal))).ToList();
        foreach (var (path, known) in _files)
            if (silent.Any(r => path.StartsWith(r, StringComparison.Ordinal))) next.TryAdd(path, known);

        _unsaved |= next.Count != _files.Count
            || next.Any(f => !_files.TryGetValue(f.Key, out var old) || old != f.Value);
        _files = next;
        if (_unsaved) Save();
    }

    private void Save()
    {
        _saved = Stopwatch.GetTimestamp();
        try
        {
            if (System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(file)) is { } directory)
                Directory.CreateDirectory(directory);
            using (var stream = File.Create(Temporary))
                JsonSerializer.Serialize(stream, new(Version, [.. _files.Values], probe), CacheJson.Default.CacheContent);
            File.Move(Temporary, file, overwrite: true);
            _unsaved = false;
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "The metadata cache {File} cannot be written", file);
            try
            {
                File.Delete(Temporary);
            }
            catch (Exception other) when (other is IOException or UnauthorizedAccessException)
            {
                logger.LogDebug(other, "{File} stays behind", Temporary);
            }
        }
    }
}
