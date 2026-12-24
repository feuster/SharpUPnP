using System.Globalization;
using System.Security;
using System.Text;
using Upnp.Core;

namespace Upnp.Server;

/// <summary>ContentDirectory:1 over a library.</summary>
internal sealed class ContentDirectory : IUpnpService
{
    // Keeps a reply well below the 4 MiB a reader accepts; a client pages on NumberReturned.
    private const int MaxPage = 500;
    // Below the 4 MiB of a reader, with room for the envelope.
    private const int MaxReplyBytes = 4 * 1024 * 1024 - 64 * 1024;
    private const string SortCapabilities =
        "dc:title,dc:date,upnp:class,upnp:artist,upnp:album,upnp:originalTrackNumber";

    private readonly IContentLibrary _library;
    private readonly TimeSpan _moderation;
    private readonly Lock _lock = new();
    private long _lastEvent;
    private bool _pending;

    public ContentDirectory(IContentLibrary library, TimeSpan moderation)
    {
        _library = library;
        _moderation = moderation;
        _lastEvent = Environment.TickCount64 - (long)moderation.TotalMilliseconds;
        library.Changed += (_, _) => OnChanged();
    }

    public string ServiceType => "urn:schemas-upnp-org:service:ContentDirectory:1";
    public string ServiceId => "urn:upnp-org:serviceId:ContentDirectory";
    public event EventHandler<StateChangedEventArgs>? StateChanged;

    public ServiceDescription Description { get; } = new(
        [
            new("GetSearchCapabilities", [Out("SearchCaps", "SearchCapabilities")]),
            new("GetSortCapabilities", [Out("SortCaps", "SortCapabilities")]),
            new("GetSystemUpdateID", [Out("Id", "SystemUpdateID")]),
            new("Browse",
            [
                In("ObjectID", "A_ARG_TYPE_ObjectID"), In("BrowseFlag", "A_ARG_TYPE_BrowseFlag"),
                In("Filter", "A_ARG_TYPE_Filter"), In("StartingIndex", "A_ARG_TYPE_Index"),
                In("RequestedCount", "A_ARG_TYPE_Count"), In("SortCriteria", "A_ARG_TYPE_SortCriteria"),
                Out("Result", "A_ARG_TYPE_Result"), Out("NumberReturned", "A_ARG_TYPE_Count"),
                Out("TotalMatches", "A_ARG_TYPE_Count"), Out("UpdateID", "A_ARG_TYPE_UpdateID"),
            ]),
            new("Search",
            [
                In("ContainerID", "A_ARG_TYPE_ObjectID"), In("SearchCriteria", "A_ARG_TYPE_SearchCriteria"),
                In("Filter", "A_ARG_TYPE_Filter"), In("StartingIndex", "A_ARG_TYPE_Index"),
                In("RequestedCount", "A_ARG_TYPE_Count"), In("SortCriteria", "A_ARG_TYPE_SortCriteria"),
                Out("Result", "A_ARG_TYPE_Result"), Out("NumberReturned", "A_ARG_TYPE_Count"),
                Out("TotalMatches", "A_ARG_TYPE_Count"), Out("UpdateID", "A_ARG_TYPE_UpdateID"),
            ]),
        ],
        [
            Variable("SearchCapabilities", "string"), Variable("SortCapabilities", "string"),
            new("SystemUpdateID", "ui4", true, null, [], null),
            Variable("A_ARG_TYPE_ObjectID", "string"), Variable("A_ARG_TYPE_Result", "string"),
            new("A_ARG_TYPE_BrowseFlag", "string", false, null, ["BrowseMetadata", "BrowseDirectChildren"], null),
            Variable("A_ARG_TYPE_Filter", "string"), Variable("A_ARG_TYPE_SortCriteria", "string"),
            Variable("A_ARG_TYPE_Index", "ui4"), Variable("A_ARG_TYPE_Count", "ui4"),
            Variable("A_ARG_TYPE_UpdateID", "ui4"),
            Variable("A_ARG_TYPE_SearchCriteria", "string"),
        ]);

    public IReadOnlyDictionary<string, string> GetEventedState() =>
        new Dictionary<string, string> { ["SystemUpdateID"] = Number(_library.SystemUpdateId) };

    public async ValueTask<SoapResponse> InvokeAsync(SoapRequest request, Uri baseUrl, CancellationToken ct)
    {
        var arguments = request.Arguments.ToDictionary(a => a.Key, a => a.Value);
        IReadOnlyList<KeyValuePair<string, string>> result = request.ActionName switch
        {
            "Browse" => await BrowseAsync(arguments, baseUrl, ct).ConfigureAwait(false),
            "Search" => await SearchAsync(arguments, baseUrl, ct).ConfigureAwait(false),
            "GetSortCapabilities" => [new("SortCaps", SortCapabilities)],
            "GetSearchCapabilities" => [new("SearchCaps", SearchCriteria.Capabilities)],
            "GetSystemUpdateID" => [new("Id", Number(_library.SystemUpdateId))],
            _ => throw new UpnpException(UpnpErrorCode.InvalidAction, "Invalid Action"),
        };
        return new(request.ServiceType, request.ActionName, result);
    }

    private async Task<IReadOnlyList<KeyValuePair<string, string>>> BrowseAsync(
        Dictionary<string, string> arguments, Uri baseUrl, CancellationToken ct)
    {
        var id = arguments["ObjectID"];
        var metadata = arguments["BrowseFlag"] switch
        {
            "BrowseMetadata" => true,
            "BrowseDirectChildren" => false,
            _ => throw InvalidArgs(),
        };
        var (start, count, sort) = Paging(arguments);
        // Read first: a change during the query must not give the old page the new ID.
        var updateId = _library.SystemUpdateId;

        var target = await _library.GetAsync(id, ct).ConfigureAwait(false)
            ?? throw new UpnpException(UpnpErrorCode.NoSuchObject, "No such object");
        BrowseResult page;
        if (metadata) page = new([target], 1);
        else if (target is DidlContainer)
            page = await _library.GetChildrenAsync(id, start, count, sort, ct).ConfigureAwait(false);
        else throw new UpnpException(new(710), "No such container");

        return Reply(page, arguments["Filter"], baseUrl, updateId);
    }

    private async Task<IReadOnlyList<KeyValuePair<string, string>>> SearchAsync(
        Dictionary<string, string> arguments, Uri baseUrl, CancellationToken ct)
    {
        var id = arguments["ContainerID"];
        var criteria = SearchCriteria.Parse(arguments["SearchCriteria"]);
        var (start, count, sort) = Paging(arguments);
        var updateId = _library.SystemUpdateId;
        if (await _library.GetAsync(id, ct).ConfigureAwait(false) is not DidlContainer)
            throw new UpnpException(new(710), "No such container");
        var page = await _library.SearchAsync(id, criteria, start, count, sort, ct).ConfigureAwait(false);
        return Reply(page, arguments["Filter"], baseUrl, updateId);
    }

    private static (int Start, int Count, List<SortField> Sort) Paging(Dictionary<string, string> arguments)
    {
        var count = Index(arguments["RequestedCount"]);
        return (Index(arguments["StartingIndex"]), count == 0 ? MaxPage : Math.Min(count, MaxPage),
            Sort(arguments["SortCriteria"]));
    }

    private IReadOnlyList<KeyValuePair<string, string>> Reply(BrowseResult page, string filter, Uri baseUrl,
        uint updateId)
    {
        var wanted = DidlFilter.Parse(filter);
        var objects = page.Objects.Select(o => wanted.Apply(Resolve(o, baseUrl))).ToList();
        var didl = DidlLiteSerializer.Write(objects);
        // Huge tags must not push the reply over what a reader accepts; the client asks for the rest.
        while (objects.Count > 1 && TooBig(didl))
        {
            objects.RemoveRange(objects.Count / 2, objects.Count - objects.Count / 2);
            didl = DidlLiteSerializer.Write(objects);
        }
        return
        [
            new("Result", didl),
            new("NumberReturned", Number(objects.Count)),
            new("TotalMatches", Number(page.TotalMatches)),
            new("UpdateID", Number(updateId)),
        ];
    }

    // The DIDL travels as escaped text. Short ones cannot be too big.
    private static bool TooBig(string didl) =>
        didl.Length > MaxReplyBytes / 8 && Encoding.UTF8.GetByteCount(SecurityElement.Escape(didl)) > MaxReplyBytes;

    private static DidlObject Resolve(DidlObject o, Uri baseUrl)
    {
        Uri Absolute(Uri uri) => uri.IsAbsoluteUri ? uri : new(baseUrl, uri);
        if (o.AlbumArtUri is { } art) o = o with { AlbumArtUri = Absolute(art) };
        return o is DidlItem item
            ? item with { Resources = [.. item.Resources.Select(r => r with { Uri = Absolute(r.Uri) })] }
            : o;
    }

    private static List<SortField> Sort(string criteria)
    {
        var fields = new List<SortField>();
        foreach (var part in criteria.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part[0] is not ('+' or '-') || !SortCapabilities.Split(',').Contains(part[1..])
                // A repeated field costs memory for every object and adds nothing.
                || fields.Any(f => f.Property == part[1..]))
                throw new UpnpException(new(709), "Unsupported or invalid sort criteria");
            fields.Add(new(part[1..], part[0] == '-'));
        }
        return fields;
    }

    // The library raises Changed as often as it likes; the event leaves at most once per interval.
    private void OnChanged()
    {
        TimeSpan wait;
        lock (_lock)
        {
            if (_pending) return;
            wait = _moderation - TimeSpan.FromMilliseconds(Environment.TickCount64 - _lastEvent);
            _pending = wait > TimeSpan.Zero;
            if (!_pending) _lastEvent = Environment.TickCount64;
        }
        if (wait <= TimeSpan.Zero)
        {
            Raise();
            return;
        }
        _ = Task.Delay(wait).ContinueWith(_ =>
        {
            lock (_lock)
            {
                _pending = false;
                _lastEvent = Environment.TickCount64;
            }
            Raise();
        }, TaskScheduler.Default);
    }

    private void Raise()
    {
        try
        {
            StateChanged?.Invoke(this, new(GetEventedState()));
        }
        catch (Exception e)
        {
            UpnpDiagnostics.Report(e);
        }
    }

    private static int Index(string text) =>
        uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? (int)Math.Min(value, int.MaxValue)
            : throw InvalidArgs();

    private static UpnpException InvalidArgs() => new(UpnpErrorCode.InvalidArgs, "Invalid Args");

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static ArgumentDescription In(string name, string variable) => new(name, ArgumentDirection.In, variable);

    private static ArgumentDescription Out(string name, string variable) => new(name, ArgumentDirection.Out, variable);

    private static StateVariable Variable(string name, string type) => new(name, type, false, null, [], null);
}
