using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Upnp.Core;
using Upnp.Ssdp;

namespace Upnp.Controller;

/// <summary>What happened to a device.</summary>
public enum DeviceEventKind
{
    /// <summary>New.</summary>
    Found,
    /// <summary>Restarted or moved; connect again.</summary>
    Updated,
    /// <summary>Said goodbye or stayed silent too long.</summary>
    Lost,
}

/// <summary>A change in the devices on the network.</summary>
/// <param name="Kind">Found, updated or lost.</param>
/// <param name="Udn">The root device.</param>
/// <param name="Location">Its description URL.</param>
public sealed record DeviceEvent(DeviceEventKind Kind, UniqueDeviceName Udn, Uri Location);

/// <summary>Keeps track of the root devices on the network.</summary>
public sealed class DeviceWatcher(ISsdpDiscovery discovery)
{
    private const string RootDevice = "upnp:rootdevice";
    private const int MaxDevices = 256;
    // One host that invents devices must not take all of them. Forged source addresses still can.
    private const int MaxDevicesPerSource = 32;
    private static readonly TimeSpan DefaultMaxAge = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan LongestMaxAge = TimeSpan.FromDays(1);

    private sealed record Seen(Uri Location, int Interface, int? BootId, long Expires, IPAddress Source);

    private sealed record Sighting(UniqueDeviceName Udn, Uri? Location, TimeSpan? MaxAge, int? BootId,
        int Interface, IPAddress Source);

    /// <summary>Reports devices until cancelled.</summary>
    public async IAsyncEnumerable<DeviceEvent> WatchAsync([EnumeratorCancellation] CancellationToken ct)
    {
        var sightings = Channel.CreateBounded<Sighting>(1024);
        using var end = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var listening = ListenAsync(sightings.Writer, end.Token);
        var searching = SearchAsync(sightings.Writer, end.Token);
        var devices = new Dictionary<UniqueDeviceName, Seen>();
        try
        {
            while (true)
            {
                var now = Environment.TickCount64;
                foreach (var (udn, gone) in devices.Where(d => d.Value.Expires <= now).ToList())
                {
                    devices.Remove(udn);
                    yield return new(DeviceEventKind.Lost, udn, gone.Location);
                }

                using var wake = CancellationTokenSource.CreateLinkedTokenSource(ct);
                if (devices.Count > 0)
                    wake.CancelAfter((int)Math.Clamp(devices.Values.Min(d => d.Expires) - now, 0, int.MaxValue));
                Sighting sighting;
                try
                {
                    sighting = await sightings.Reader.ReadAsync(wake.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    continue;
                }

                if (Apply(devices, sighting) is { } change) yield return change;
            }
        }
        finally
        {
            await end.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(listening, searching).ConfigureAwait(false);
        }
    }

    private static DeviceEvent? Apply(Dictionary<UniqueDeviceName, Seen> devices, Sighting sighting)
    {
        var known = devices.GetValueOrDefault(sighting.Udn);
        if (sighting.Location is not { } location)
            return devices.Remove(sighting.Udn) ? new(DeviceEventKind.Lost, sighting.Udn, known!.Location) : null;
        if (known is null && (devices.Count >= MaxDevices
            || devices.Values.Count(d => d.Source.Equals(sighting.Source)) >= MaxDevicesPerSource)) return null;

        var age = sighting.MaxAge ?? DefaultMaxAge;
        var expires = Environment.TickCount64 + (long)(age < LongestMaxAge ? age : LongestMaxAge).TotalMilliseconds;
        if (known is null)
        {
            devices[sighting.Udn] = new(location, sighting.Interface, sighting.BootId, expires, sighting.Source);
            return new(DeviceEventKind.Found, sighting.Udn, location);
        }

        // One device is announced on several addresses; only a real move or restart is news.
        var restarted = sighting.BootId is { } boot && known.BootId is { } before && boot != before;
        var moved = known.Location != location && known.Interface == sighting.Interface
            && (known.Location.Host == location.Host || (IsIPv4(known.Location) && IsIPv4(location)));
        var changed = restarted || moved;
        devices[sighting.Udn] = new(changed ? location : known.Location,
            changed ? sighting.Interface : known.Interface, sighting.BootId ?? known.BootId, expires, known.Source);
        return restarted || moved ? new(DeviceEventKind.Updated, sighting.Udn, location) : null;
    }

    private static bool IsIPv4(Uri uri) => uri.HostNameType == UriHostNameType.IPv4;

    private async Task ListenAsync(ChannelWriter<Sighting> writer, CancellationToken ct)
    {
        try
        {
            await foreach (var n in discovery.ListenAsync(ct).ConfigureAwait(false))
                if (n.NotificationType == RootDevice)
                    await writer.WriteAsync(new(n.Usn.Udn,
                        n.Kind == SsdpNotificationKind.ByeBye ? null : n.Location, n.MaxAge, n.BootId,
                        n.Interface.InterfaceIndex, n.Source.Address), ct)
                        .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            // Without announcements the list would silently go stale.
            writer.TryComplete(e);
        }
    }

    private async Task SearchAsync(ChannelWriter<Sighting> writer, CancellationToken ct)
    {
        try
        {
            await foreach (var m in discovery.SearchAsync(RootDevice, 2, ct).ConfigureAwait(false))
                await writer.WriteAsync(new(m.Usn.Udn, m.Location, m.MaxAge, m.BootId,
                    m.Interface.InterfaceIndex, m.Source.Address), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception e) when (e is IOException or SocketException or ChannelClosedException)
        {
            // Announcements still arrive.
            UpnpDiagnostics.Report(e);
        }
    }
}
