using System.Globalization;
using System.Net;
using Upnp.Core;

namespace Upnp.Ssdp;

/// <summary>Decides what answers a search gets. Limits how often one source is answered.</summary>
internal sealed class SearchResponder(IReadOnlyList<(string Type, UniqueServiceName Usn)> entries, TimeProvider time)
{
    private const int SearchesPerWindow = 10;
    private const int MaxSources = 256;
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);
    private readonly Dictionary<IPAddress, (long Start, int Count)> _sources = [];

    /// <returns>The matching entries and the longest delay a reply may have; empty when the search is ignored.</returns>
    public (IReadOnlyList<(string Type, UniqueServiceName Usn)> Matches, TimeSpan MaxDelay) Answer(
        SsdpDatagram search, IPAddress source, bool multicast)
    {
        var headers = search.Headers;
        if (headers.GetValueOrDefault("MAN") != "\"ssdp:discover\""
            || !headers.TryGetValue("ST", out var target))
            return ([], default);

        var maxDelay = TimeSpan.FromSeconds(1);
        if (multicast)
        {
            if (!int.TryParse(headers.GetValueOrDefault("MX"), CultureInfo.InvariantCulture, out var mx) || mx < 1)
                return ([], default);
            maxDelay = TimeSpan.FromSeconds(Math.Min(mx, 5));
        }

        // A lower version than announced is answered as the version that was asked for.
        var matches = target == "ssdp:all"
            ? entries
            : entries.Where(e => UpnpTypes.Serves(e.Type, target))
                .Select(e => e.Type == target ? e : (target, e.Usn with { Target = target }))
                .ToList();
        return matches.Count > 0 && Allowed(source) ? (matches, maxDelay) : ([], default);
    }

    private bool Allowed(IPAddress source)
    {
        var now = time.GetTimestamp();
        if (!_sources.TryGetValue(source, out var seen) || time.GetElapsedTime(seen.Start, now) >= Window)
        {
            // Spoofed sources must not grow the table without end. One that is done or has asked least makes
            // room, so that a flood does not free a source that is over its limit.
            if (_sources.Count >= MaxSources && !_sources.ContainsKey(source))
                _sources.Remove(_sources.MinBy(s => time.GetElapsedTime(s.Value.Start, now) >= Window
                    ? 0
                    : s.Value.Count).Key);
            seen = (now, 0);
        }
        _sources[source] = (seen.Start, seen.Count + 1);
        return seen.Count < SearchesPerWindow;
    }
}
