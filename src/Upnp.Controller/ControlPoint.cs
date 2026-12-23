using System.Net;
using Upnp.Core;

namespace Upnp.Controller;

/// <summary>Settings of a control point.</summary>
public sealed record ControlPointOptions
{
    /// <summary>How long a device may take to answer.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(10);
}

/// <summary>Connects to devices.</summary>
public sealed class ControlPoint(ControlPointOptions? options = null) : IDisposable
{
    private const int MaxDescriptionBytes = 256 * 1024;
    private readonly DeviceHttp _http = new((options ?? new()).Timeout);

    /// <summary>Reads the description of a device.</summary>
    /// <param name="location">The description URL, as discovery reports it.</param>
    /// <param name="ct">Gives up.</param>
    /// <exception cref="UpnpParseException">The description cannot be read or points away from the device.</exception>
    /// <exception cref="HttpRequestException">The device cannot be reached.</exception>
    /// <exception cref="TimeoutException">No answer in time.</exception>
    public async Task<RemoteDevice> ConnectAsync(Uri location, CancellationToken ct)
    {
        if (!IsWeb(location)) throw Refused(location);
        using var request = new HttpRequestMessage(HttpMethod.Get, location);
        var (status, body, _) = await _http.SendAsync(request, MaxDescriptionBytes, ct).ConfigureAwait(false);
        if (status != HttpStatusCode.OK)
            throw UpnpDiagnostics.Report(new HttpRequestException($"{location} answered {(int)status}.", null, status));

        var description = DeviceDescriptionSerializer.Read(body);
        var services = new List<RemoteService>();
        var pending = new Queue<DeviceInfo>([description.Device]);
        while (pending.TryDequeue(out var device))
        {
            foreach (var service in device.Services)
                services.Add(new(_http, service.ServiceType, service.ServiceId,
                    Own(description, location, service.ControlUrl),
                    service.EventSubUrl is { OriginalString.Length: > 0 } events
                        ? Own(description, location, events)
                        : null));
            foreach (var child in device.EmbeddedDevices) pending.Enqueue(child);
        }
        return new(description, location, services);
    }

    /// <inheritdoc/>
    public void Dispose() => _http.Dispose();

    // A description must not send us to other hosts, or to files.
    private static Uri Own(DeviceDescription description, Uri location, Uri url)
    {
        var target = description.Resolve(location, url);
        return IsWeb(target) && string.Equals(target.IdnHost, location.IdnHost, StringComparison.OrdinalIgnoreCase)
            ? target
            : throw Refused(target);
    }

    private static bool IsWeb(Uri url) => url.IsAbsoluteUri && url.Scheme is "http" or "https";

    private static UpnpParseException Refused(Uri url) =>
        UpnpDiagnostics.Report(new UpnpParseException($"Refused URL '{url.OriginalString}'."));
}
