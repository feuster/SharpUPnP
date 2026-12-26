using Microsoft.Extensions.Logging;
using Upnp.Core;

namespace Upnp.Server;

// One folder read anew into a copy of a tree: what was added or deleted through the server shows at once, without
// waiting for a scan. Artists and albums learn of new files at the next scan.
internal sealed partial class FolderScanner
{
    public Snapshot Patch(Snapshot from, string folder, CancellationToken ct)
    {
        var root = Roots.Where(r => IsWithin(folder, r)).MaxBy(r => r.Length);
        if (root is null) return from;
        _next = Copy(from);
        _songs.Clear();
        _playlists.Clear();
        _albumArtists.Clear();
        _known.Clear();

        var directory = new DirectoryInfo(folder);
        var id = FolderId(root, directory.FullName);
        var before = _next.Children.GetValueOrDefault(id)?.ToList() ?? [];
        var entries = directory.Exists
            ? directory.EnumerateFileSystemInfos().Where(e => !Skipped(e)).ToList()
            : [];
        var gone = new HashSet<Uri>();

        // Everything but the folders that are still there goes, and comes back from the disk.
        var folders = new List<DidlObject>();
        foreach (var child in before)
        {
            if (_next.Folders.TryGetValue(child.Id, out var path) && Directory.Exists(path)) folders.Add(child);
            else Remove(child, gone);
        }
        if (_next.Children.ContainsKey(id) || entries.Count > 0)
        {
            Ensure(root, directory);
            _next.Children[id] = folders;
        }

        var covers = entries.OfType<FileInfo>().Where(f => IsCover(f.Name)).ToList();
        var cover = covers.FirstOrDefault(f => f.Name.StartsWith("cover", StringComparison.OrdinalIgnoreCase))
            ?? covers.FirstOrDefault();
        if (cover is not null) _next.Files[cover.FullName] = (cover.Length, cover.LastWriteTimeUtc, new());
        foreach (var file in entries.OfType<FileInfo>())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (Upnp.Server.Playlists.IsPlaylist(file.Name))
                {
                    var playlist = Container(Hash($"playlist|{root}|{Relative(root, file.FullName)}"), id,
                        Path.GetFileNameWithoutExtension(file.Name), Playlist);
                    _next.Files[file.FullName] = (file.Length, file.LastWriteTimeUtc, new());
                    _next.Playlists[playlist.Id] = file.FullName;
                    Add(id, playlist);
                    _playlists.Add((playlist.Id, file));
                }
                else if (!IsCover(file.Name) && MediaFormats.TryGet(file.Name, out var format))
                {
                    if (from.Files.TryGetValue(file.FullName, out var known) && known.Size == file.Length
                        && known.Written == file.LastWriteTimeUtc)
                        _known[file.FullName] = known.Metadata;
                    // One that was listed and not read yet is left to the scan.
                    else if (!from.Media.ContainsKey(Hash($"file|{root}|{Relative(root, file.FullName)}")
                        + file.Extension.ToLowerInvariant()))
                        _known[file.FullName] = MediaMetadata.Read(file.FullName, format.Mime, probe);
                    Add(id, Item(root, file, id, format.Mime, cover));
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning(e, "{Path} cannot be read", file.FullName);
            }
        }

        FillPlaylists(complete: true, ct);
        // What is gone is gone from artists, albums and other playlists too.
        gone.ExceptWith(_next.Children.GetValueOrDefault(id)?.OfType<DidlItem>().Select(i => i.Resources[0].Uri) ?? []);
        if (gone.Count > 0) Purge(gone);
        Settle(id);
        _next.Fingerprint = Fingerprint(_next);
        _known.Clear();
        _playlists.Clear();
        return _next;
    }

    private static bool IsWithin(string path, string root) =>
        (path.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar).StartsWith(
            root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static string FolderId(string root, string folder) => Hash($"folder|{root}|{Relative(root, folder)}");

    // The lists are copied: the tree someone is reading stays as it is.
    private static Snapshot Copy(Snapshot from)
    {
        var copy = new Snapshot();
        foreach (var (key, value) in from.Objects) copy.Objects[key] = value;
        foreach (var (key, value) in from.Children) copy.Children[key] = [.. value];
        foreach (var (key, value) in from.Media) copy.Media[key] = value;
        foreach (var (key, value) in from.Art) copy.Art[key] = value;
        foreach (var (key, value) in from.Files) copy.Files[key] = value;
        foreach (var (key, value) in from.Folders) copy.Folders[key] = value;
        foreach (var (key, value) in from.Playlists) copy.Playlists[key] = value;
        return copy;
    }

    // The container of a folder, and those of the folders above it, where they are missing.
    private void Ensure(string root, DirectoryInfo directory)
    {
        var id = FolderId(root, directory.FullName);
        if (_next.Children.ContainsKey(id)) return;
        var top = string.Equals(directory.FullName.TrimEnd(Path.DirectorySeparatorChar),
            root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
        var parent = "folders";
        if (!top)
        {
            Ensure(root, directory.Parent!);
            parent = FolderId(root, directory.Parent!.FullName);
        }
        var container = Container(id, parent, directory.Name.TrimEnd(Path.DirectorySeparatorChar),
            "object.container.storageFolder");
        _next.Folders[id] = directory.FullName;
        Add(parent, container);
    }

    private void Remove(DidlObject child, HashSet<Uri> gone)
    {
        foreach (var below in _next.Children.GetValueOrDefault(child.Id) ?? []) Remove(below, gone);
        if (child is DidlItem { Resources: [var resource, ..] })
        {
            var uri = resource.Uri.OriginalString;
            // Entries of a playlist only name a file: it may well be there still.
            if (uri.StartsWith("media/", StringComparison.Ordinal) && _next.Media.TryGetValue(uri[6..], out var file)
                && !File.Exists(file.Path))
            {
                gone.Add(resource.Uri);
                _next.Media.Remove(uri[6..]);
                _next.Files.Remove(file.Path);
                _next.Art.Remove(child.Id);
            }
        }
        if (_next.Playlists.Remove(child.Id, out var list)) _next.Files.Remove(list);
        _next.Folders.Remove(child.Id);
        _next.Children.Remove(child.Id);
        _next.Objects.Remove(child.Id);
    }

    private void Purge(HashSet<Uri> gone)
    {
        foreach (var (id, list) in _next.Children.ToList())
        {
            if (!_next.Children.ContainsKey(id)) continue;
            var removed = list.OfType<DidlItem>().Where(i => gone.Contains(i.Resources[0].Uri)).ToList();
            if (removed.Count == 0) continue;
            foreach (var item in removed)
            {
                list.Remove(item);
                _next.Objects.Remove(item.Id);
            }
            Settle(id);
        }
    }

    // Order and counts of a list that changed; an empty container goes, and then its parent may be one.
    private void Settle(string id)
    {
        while (_next.Children.TryGetValue(id, out var list) && _next.Objects[id] is DidlContainer container)
        {
            var parent = container.ParentId;
            var siblings = _next.Children.GetValueOrDefault(parent);
            var at = siblings?.FindIndex(c => c.Id == id) ?? -1;
            if (list.Count == 0 && parent is not ("0" or "-1" or "folders"))
            {
                if (at >= 0) siblings!.RemoveAt(at);
                _next.Children.Remove(id);
                _next.Objects.Remove(id);
                _next.Folders.Remove(id);
                _next.Playlists.Remove(id);
                id = parent;
                continue;
            }
            if (container.UpnpClass != Playlist && id != "0") list.Sort(NaturalOrder);
            var counted = container with { ChildCount = list.Count };
            _next.Objects[id] = counted;
            if (at >= 0) siblings![at] = counted;
            if (parent is "0" or "-1") return;
            id = parent;
        }
    }
}
