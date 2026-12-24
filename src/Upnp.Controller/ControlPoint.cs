using System.Globalization;
using System.Net;
using Upnp.Core;
using Upnp.Ssdp;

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
    private const int MaxDevices = 64;
    private const int MaxAddresses = 4;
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

    /// <summary>Searches once and connects to every device found, by name.</summary>
    /// <remarks>A device answering on several addresses is reached over IPv4 when possible: the media URLs a
    /// server hands out use the same address, and many renderers know IPv4 only.</remarks>
    /// <param name="discovery">How to search.</param>
    /// <param name="deviceType">The device type searched for.</param>
    /// <param name="failed">Told about a device that cannot be connected to.</param>
    /// <param name="ct">Gives up.</param>
    public async Task<IReadOnlyList<RemoteDevice>> FindAsync(ISsdpDiscovery discovery, string deviceType,
        Action<Uri, Exception>? failed, CancellationToken ct)
    {
        // Anyone on the network can invent answers.
        var devices = new Dictionary<UniqueDeviceName, Dictionary<Uri, int>>();
        await foreach (var answer in discovery.SearchAsync(deviceType, 2, ct).ConfigureAwait(false))
        {
            if (!devices.TryGetValue(answer.Usn.Udn, out var addresses))
            {
                if (devices.Count >= MaxDevices) continue;
                devices[answer.Usn.Udn] = addresses = [];
            }
            if (addresses.Count < MaxAddresses) addresses.TryAdd(answer.Location, answer.Interface.InterfaceIndex);
        }

        var found = new List<RemoteDevice>();
        await Parallel.ForEachAsync(devices.Values,
            new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct }, async (addresses, token) =>
            {
                var failures = new HashSet<Uri>();
                (Uri Location, Exception Error)? last = null;
                foreach (var location in addresses.Keys
                    .OrderBy(l => l.HostNameType == UriHostNameType.IPv4 ? 0 : 1))
                {
                    try
                    {
                        var device = await ConnectAsync(location, token).ConfigureAwait(false);
                        device.Addresses = [.. addresses.Where(x => !failures.Contains(x.Key))
                            .Select(x => (x.Key, x.Value))];
                        lock (found) found.Add(device);
                        return;
                    }
                    catch (Exception e) when (e is HttpRequestException or TimeoutException or UpnpParseException)
                    {
                        failures.Add(location);
                        last = (location, e);
                    }
                }
                // Once for the device, and only when none of its addresses worked.
                if (failed is not null && last is { } failure)
                    lock (found) failed(failure.Location, failure.Error);
            }).ConfigureAwait(false);
        return [.. found.OrderBy(d => d.Description.Device.FriendlyName, StringComparer.OrdinalIgnoreCase)];
    }

    /// <inheritdoc/>
    public void Dispose() => _http.Dispose();

    // A description must not send us to other hosts, or to files.
    private static Uri Own(DeviceDescription description, Uri location, Uri url)
    {
        var target = description.Resolve(location, url);
        return (IsWeb(target) ? OnDevice(location, target) : null) ?? throw Refused(target);
    }

    // Null for another host. A device cannot know the zone we reach its link-local address by.
    internal static Uri? OnDevice(Uri location, Uri target)
    {
        if (string.Equals(target.IdnHost, location.IdnHost, StringComparison.OrdinalIgnoreCase)) return target;
        if (!IPAddress.TryParse(location.DnsSafeHost, out var ours) || !ours.IsIPv6LinkLocal
            || !IPAddress.TryParse(target.DnsSafeHost, out var theirs) || !theirs.IsIPv6LinkLocal || theirs.ScopeId != 0
            || !theirs.GetAddressBytes().AsSpan().SequenceEqual(ours.GetAddressBytes())) return null;
        return new(string.Create(CultureInfo.InvariantCulture,
            $"{target.Scheme}://[{ours}]:{target.Port}{target.PathAndQuery}"));
    }

    private static bool IsWeb(Uri url) => url.IsAbsoluteUri && url.Scheme is "http" or "https";

    private static UpnpParseException Refused(Uri url) =>
        UpnpDiagnostics.Report(new UpnpParseException($"Refused URL '{url.OriginalString}'."));
}
