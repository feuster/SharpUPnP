using Upnp.Core;

namespace Upnp.Server;

/// <summary>The Filter argument: required properties stay, optional ones only when asked for.</summary>
internal sealed class DidlFilter
{
    private readonly HashSet<string>? _wanted;

    private DidlFilter(HashSet<string>? wanted) => _wanted = wanted;

    public static DidlFilter Parse(string filter) => new(filter.Trim() == "*"
        ? null
        : [.. filter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]);

    public DidlObject Apply(DidlObject o)
    {
        if (_wanted is null) return o;
        bool Has(string name) => _wanted.Contains(name);

        o = o with
        {
            Creator = Has("dc:creator") ? o.Creator : null,
            Artist = Has("upnp:artist") ? o.Artist : null,
            Album = Has("upnp:album") ? o.Album : null,
            Genre = Has("upnp:genre") ? o.Genre : null,
            Date = Has("dc:date") ? o.Date : null,
            OriginalTrackNumber = Has("upnp:originalTrackNumber") ? o.OriginalTrackNumber : null,
            AlbumArtUri = Has("upnp:albumArtURI") ? o.AlbumArtUri : null,
        };
        return o switch
        {
            DidlContainer container => container with
            {
                ChildCount = Has("@childCount") || Has("container@childCount") ? container.ChildCount : null,
                Searchable = (Has("@searchable") || Has("container@searchable")) && container.Searchable,
            },
            // Asking for an attribute of res asks for res.
            DidlItem item => item with
            {
                Resources = _wanted.Any(w => w == "res" || w.StartsWith("res@", StringComparison.Ordinal))
                    ? [.. item.Resources.Select(r => r with
                    {
                        Size = Has("res@size") ? r.Size : null,
                        Duration = Has("res@duration") ? r.Duration : null,
                        Resolution = Has("res@resolution") ? r.Resolution : null,
                    })]
                    : [],
            },
            _ => o,
        };
    }
}
