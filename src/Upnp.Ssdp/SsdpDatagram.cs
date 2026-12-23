using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Upnp.Ssdp;

internal enum SsdpKind { Search, Notify, Response }

/// <summary>One SSDP message as it travels in a UDP datagram.</summary>
internal sealed record SsdpDatagram(SsdpKind Kind, IReadOnlyDictionary<string, string> Headers)
{
    private const int MaxBytes = 8 * 1024;

    public static bool TryParse(ReadOnlySpan<byte> data, [NotNullWhen(true)] out SsdpDatagram? datagram)
    {
        datagram = null;
        if (data.Length > MaxBytes) return false;

        var lines = Encoding.UTF8.GetString(data).Split('\n');
        var start = lines[0].TrimEnd();
        SsdpKind kind;
        if (start.StartsWith("M-SEARCH * HTTP/1.", StringComparison.Ordinal)) kind = SsdpKind.Search;
        else if (start.StartsWith("NOTIFY * HTTP/1.", StringComparison.Ordinal)) kind = SsdpKind.Notify;
        else if (start.StartsWith("HTTP/1.", StringComparison.Ordinal) && start.Split(' ') is [_, "200", ..])
            kind = SsdpKind.Response;
        else return false;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':');
            if (colon > 0) headers.TryAdd(line[..colon].Trim(), line[(colon + 1)..].Trim());
        }

        datagram = new(kind, headers);
        return true;
    }

    public byte[] ToBytes()
    {
        var text = new StringBuilder(Kind switch
        {
            SsdpKind.Search => "M-SEARCH * HTTP/1.1",
            SsdpKind.Notify => "NOTIFY * HTTP/1.1",
            _ => "HTTP/1.1 200 OK",
        }).Append("\r\n");

        foreach (var (name, value) in Headers)
        {
            if (name.AsSpan().IndexOfAny('\r', '\n', ':') >= 0 || value.AsSpan().IndexOfAny('\r', '\n') >= 0)
                throw new ArgumentException($"Header '{name.ReplaceLineEndings(" ")}' contains a line break or colon.");
            text.Append(name).Append(": ").Append(value).Append("\r\n");
        }

        return Encoding.UTF8.GetBytes(text.Append("\r\n").ToString());
    }
}
