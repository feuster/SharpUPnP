using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using Upnp.Core;

namespace Upnp.Controller;

/// <summary>A device that was connected to.</summary>
public sealed class RemoteDevice
{
    private readonly List<RemoteService> _services;

    internal RemoteDevice(DeviceDescription description, Uri location, List<RemoteService> services)
    {
        Description = description;
        Location = location;
        _services = services;
    }

    /// <summary>The device description.</summary>
    public DeviceDescription Description { get; }

    /// <summary>Where it was fetched from.</summary>
    public Uri Location { get; }

    // Every address a search saw, with the local interface that heard it.
    internal IReadOnlyList<(Uri Location, int Interface)> Addresses { get; set; } = [];

    /// <summary>The address of this device on a network the other one is on too, IPv4 first. Connect to a media
    /// server there before handing its media URLs to a renderer.</summary>
    public Uri LocationNear(RemoteDevice other)
    {
        var theirs = other.Addresses.Select(a => a.Interface).ToHashSet();
        return Addresses.Where(a => theirs.Contains(a.Interface))
            .OrderBy(a => a.Location.HostNameType == UriHostNameType.IPv4 ? 0 : 1)
            .Select(a => a.Location).FirstOrDefault() ?? Location;
    }

    /// <summary>The first service of this type, in the device or an embedded one. A higher version counts.</summary>
    public RemoteService? Service(string serviceType)
    {
        var (type, version) = Split(serviceType);
        return _services.FirstOrDefault(s => Split(s.ServiceType) is var found
            && found.Type == type && found.Version >= version);
    }

    private static (string Type, int Version) Split(string serviceType)
    {
        var colon = serviceType.LastIndexOf(':');
        return colon > 0 && int.TryParse(serviceType.AsSpan(colon + 1), NumberStyles.None,
            CultureInfo.InvariantCulture, out var version)
            ? (serviceType[..colon], version)
            : (serviceType, 0);
    }
}

/// <summary>A service of a remote device.</summary>
public sealed class RemoteService
{
    private const int MaxReplyBytes = 4 * 1024 * 1024;
    private readonly DeviceHttp _http;

    internal RemoteService(DeviceHttp http, string serviceType, string serviceId, Uri controlUrl, Uri? eventSubUrl)
    {
        _http = http;
        ServiceType = serviceType;
        ServiceId = serviceId;
        ControlUrl = controlUrl;
        EventSubUrl = eventSubUrl;
    }

    /// <summary>Service type URN as the device names it.</summary>
    public string ServiceType { get; }

    /// <summary>Service ID.</summary>
    public string ServiceId { get; }

    /// <summary>SOAP URL.</summary>
    public Uri ControlUrl { get; }

    /// <summary>Eventing URL, null when the service has no events.</summary>
    public Uri? EventSubUrl { get; }

    internal async Task<(HttpStatusCode Status, HttpResponseHeaders Headers)> SendEventRequestAsync(
        HttpRequestMessage request, CancellationToken ct)
    {
        var reply = await _http.SendAsync(request, 1024, ct).ConfigureAwait(false);
        return (reply.Status, reply.Headers);
    }

    /// <summary>Calls an action and returns its out arguments by name.</summary>
    /// <exception cref="UpnpException">The device refused the action.</exception>
    /// <exception cref="HttpRequestException">The device cannot be reached or does not speak SOAP.</exception>
    /// <exception cref="TimeoutException">No answer in time.</exception>
    /// <exception cref="UpnpParseException">The answer cannot be read.</exception>
    public async Task<IReadOnlyDictionary<string, string>> InvokeAsync(string action,
        IReadOnlyList<KeyValuePair<string, string>> arguments, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ControlUrl)
        {
            Content = new ByteArrayContent(SoapSerializer.WriteRequest(new(ServiceType, action, arguments))),
        };
        request.Content.Headers.ContentType = new("text/xml") { CharSet = "\"utf-8\"" };
        request.Headers.TryAddWithoutValidation("SOAPACTION", $"\"{ServiceType}#{action}\"");

        var (status, body, _) = await _http.SendAsync(request, MaxReplyBytes, ct).ConfigureAwait(false);
        // A fault arrives with status 500; reading it throws.
        if (status is not (HttpStatusCode.OK or HttpStatusCode.InternalServerError))
            throw UpnpDiagnostics.Report(new HttpRequestException($"{action} answered {(int)status}.", null, status));
        var response = SoapSerializer.ReadResponse(body);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in response.Arguments) result[name] = value;
        return result;
    }
}
