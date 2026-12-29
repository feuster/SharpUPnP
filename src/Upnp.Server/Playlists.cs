using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Upnp.Server;

/// <summary>One line of a playlist that names something to play.</summary>
internal readonly record struct PlaylistEntry(string Target, string? Title, string? Logo = null);

/// <summary>Reads M3U, M3U8 and PLS playlists. Nothing is opened or fetched here.</summary>
internal static partial class Playlists
{
    // The picture of a station or channel, as IPTV and radio lists name it.
    [GeneratedRegex("\\btvg-logo=\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex LogoAttribute();

    private const long MaxBytes = 4 * 1024 * 1024;
    private const int MaxEntries = 10_000;
    private static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);

    public static bool IsPlaylist(string name) =>
        Path.GetExtension(name).ToLowerInvariant() is ".m3u" or ".m3u8" or ".pls";

    /// <summary>Empty for a file that is too big or is a stream's manifest.</summary>
    public static IReadOnlyList<PlaylistEntry> Read(FileInfo file) => file.Length > MaxBytes
        ? []
        : Parse(Decode(File.ReadAllBytes(file.FullName)),
            file.Extension.Equals(".pls", StringComparison.OrdinalIgnoreCase));

    private static string Decode(byte[] bytes)
    {
        ReadOnlySpan<byte> text = bytes;
        if (text.StartsWith("\uFEFF"u8)) text = text[3..];
        try
        {
            return Strict.GetString(text);
        }
        catch (DecoderFallbackException)
        {
            // Old .m3u files are in the system's code page; Latin-1 reads most of them.
            return Encoding.Latin1.GetString(text);
        }
    }

    /// <summary>A name read as Latin-1, as the DOS and Windows code pages would read it: old playlists come in
    /// those.</summary>
    public static IEnumerable<string> OtherReadings(string name)
    {
        if (name.All(char.IsAscii) || name.Any(c => c > 0xFF)) yield break;
        var bytes = Encoding.Latin1.GetBytes(name);
        foreach (var page in new[] { 850, 1252 })
            if (CodePagesEncodingProvider.Instance.GetEncoding(page) is { } encoding)
                yield return encoding.GetString(bytes);
    }

    internal static IReadOnlyList<PlaylistEntry> Parse(string text, bool pls)
    {
        // An HLS manifest lists the pieces of one stream, not things to choose from.
        if (text.Contains("#EXT-X-", StringComparison.Ordinal)) return [];
        var lines = text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return pls ? Pls(lines) : M3u(lines);
    }

    private static List<PlaylistEntry> M3u(string[] lines)
    {
        var entries = new List<PlaylistEntry>();
        string? title = null, logo = null;
        foreach (var line in lines)
        {
            if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
            {
                title = Title(line);
                logo = LogoAttribute().Match(line) is { Success: true } found ? found.Groups[1].Value : null;
            }
            else if (line[0] != '#')
            {
                entries.Add(new(line, title, logo));
                title = logo = null;
                if (entries.Count == MaxEntries) break;
            }
        }
        return entries;
    }

    // Attributes before the title may hold commas inside quotes.
    private static string? Title(string line)
    {
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') quoted = !quoted;
            else if (line[i] == ',' && !quoted)
                return line[(i + 1)..].Trim() is { Length: > 0 } title ? title : null;
        }
        return null;
    }

    private static List<PlaylistEntry> Pls(string[] lines)
    {
        var files = new SortedDictionary<int, string>();
        var titles = new Dictionary<int, string>();
        foreach (var line in lines)
        {
            var at = line.IndexOf('=');
            if (at < 0) continue;
            var (key, value) = (line[..at].Trim(), line[(at + 1)..].Trim());
            if (value.Length == 0) continue;
            if (Number(key, "File") is { } file && files.Count < MaxEntries) files[file] = value;
            else if (Number(key, "Title") is { } title && titles.Count < MaxEntries) titles[title] = value;
        }
        return [.. files.Select(f => new PlaylistEntry(f.Value, titles.GetValueOrDefault(f.Key)))];
    }

    private static int? Number(string key, string name) =>
        key.StartsWith(name, StringComparison.OrdinalIgnoreCase)
        && int.TryParse(key.AsSpan(name.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? number : null;
}
