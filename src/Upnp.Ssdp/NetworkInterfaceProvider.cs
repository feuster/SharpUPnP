using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Upnp.Core;

namespace Upnp.Ssdp;

/// <summary>Supplies the addresses SSDP may use.</summary>
public interface INetworkInterfaceProvider
{
    /// <summary>Private and link-local addresses of interfaces that are up and can multicast.</summary>
    IReadOnlyList<LocalEndpointInfo> GetEligibleInterfaces();

    /// <summary>Raised after addresses changed.</summary>
    event EventHandler? Changed;
}

/// <summary>A network adapter of this machine, for a user to choose.</summary>
/// <param name="Name">Kind, number and MAC address, as in "LAN 1 (00:11:22:33:44:55)".</param>
/// <param name="Mac">The MAC address; numbers can change when adapters come or go, this does not.</param>
public sealed record NetworkAdapter(string Name, string Mac);

/// <summary>The interfaces of this machine.</summary>
public sealed partial class NetworkInterfaceProvider : INetworkInterfaceProvider, IDisposable
{
    private readonly Timer _debounce;
    // Empty: every adapter.
    private readonly HashSet<string> _macs = [];

    /// <summary>Starts watching for address changes.</summary>
    /// <param name="adapters">The only adapters to use, each as a MAC address or a <see cref="NetworkAdapter"/>
    /// name; none for all.</param>
    /// <exception cref="ArgumentException">An entry holds no MAC address.</exception>
    public NetworkInterfaceProvider(IEnumerable<string>? adapters = null)
    {
        foreach (var adapter in adapters ?? [])
            _macs.Add(MacOf(adapter) ?? throw new ArgumentException($"No MAC address in '{adapter}'.",
                nameof(adapters)));
        _debounce = new Timer(_ => RaiseChanged());
        NetworkChange.NetworkAddressChanged += OnAddressChanged;
    }

    /// <inheritdoc/>
    public event EventHandler? Changed;

    // On a timer thread an exception from a subscriber would end the process.
    internal void RaiseChanged()
    {
        // One by one, so a failing subscriber does not leave the others on old sockets.
        foreach (var handler in Delegate.EnumerateInvocationList(Changed))
        {
            try
            {
                handler(this, EventArgs.Empty);
            }
            catch (Exception e)
            {
                UpnpDiagnostics.Report(e);
            }
        }
    }

    // Changes arrive in bursts; wait until they stop for a second.
    private void OnAddressChanged(object? sender, EventArgs e) => _debounce.Change(1000, Timeout.Infinite);

    /// <inheritdoc/>
    public IReadOnlyList<LocalEndpointInfo> GetEligibleInterfaces()
    {
        var result = new List<LocalEndpointInfo>();
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (_macs.Count > 0 && !_macs.Contains(Mac(adapter))) continue;
                var properties = adapter.GetIPProperties();
                foreach (var unicast in properties.UnicastAddresses)
                {
                    var address = unicast.Address;
                    if (!IsEligible(adapter.OperationalStatus, adapter.NetworkInterfaceType, adapter.SupportsMulticast,
                            address))
                        continue;
                    var index = address.AddressFamily == AddressFamily.InterNetwork
                        ? properties.GetIPv4Properties().Index
                        : properties.GetIPv6Properties().Index;
                    result.Add(new(address, Prefix(address, unicast.PrefixLength), index, adapter.Name));
                }
            }
        }
        catch (NetworkInformationException e)
        {
            UpnpDiagnostics.Report(e);
        }
        return result;
    }

    /// <summary>The adapters that have a MAC address, those that are down included.</summary>
    public static IReadOnlyList<NetworkAdapter> GetAdapters()
    {
        try
        {
            return Name(NetworkInterface.GetAllNetworkInterfaces()
                .Where(a => a.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(a => (Mac(a), IsWireless(a))));
        }
        catch (NetworkInformationException e)
        {
            UpnpDiagnostics.Report(e);
            return [];
        }
    }

    /// <summary>The MAC address in a setting, null when it holds none.</summary>
    public static string? MacOf(string adapter) => MacPattern().Match(adapter) is { Success: true } match
        ? match.Value.Replace('-', ':').ToUpperInvariant()
        : null;

    // Sorted by MAC, so that the numbers do not depend on the order the system reports.
    internal static IReadOnlyList<NetworkAdapter> Name(IEnumerable<(string Mac, bool Wireless)> adapters)
    {
        int lan = 0, wifi = 0;
        return [.. adapters.Where(a => MacOf(a.Mac) is not null).DistinctBy(a => a.Mac)
            .OrderBy(a => a.Mac, StringComparer.Ordinal)
            .Select(a => new NetworkAdapter(
                $"{(a.Wireless ? "WIFI" : "LAN")} {(a.Wireless ? ++wifi : ++lan)} ({a.Mac})", a.Mac))];
    }

    private static string Mac(NetworkInterface adapter) =>
        string.Join(':', adapter.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2")));

    // Linux may report a wireless adapter as Ethernet.
    private static bool IsWireless(NetworkInterface adapter) =>
        adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211
        || (OperatingSystem.IsLinux() && Directory.Exists($"/sys/class/net/{adapter.Name}/wireless"));

    // Six pairs, not a part of something longer.
    [GeneratedRegex("(?<![0-9A-Fa-f:-])[0-9A-Fa-f]{2}([:-][0-9A-Fa-f]{2}){5}(?![0-9A-Fa-f:-])")]
    private static partial Regex MacPattern();

    // DHCPv6 hands out /128, which would contain no other device of the link.
    internal static int Prefix(IPAddress address, int reported) =>
        address.AddressFamily == AddressFamily.InterNetworkV6 && reported == 128 ? 64 : reported;

    internal static bool IsEligible(OperationalStatus status, NetworkInterfaceType type, bool multicast,
        IPAddress address) =>
        status == OperationalStatus.Up && type != NetworkInterfaceType.Loopback && multicast
        && !IPAddress.IsLoopback(address) && LocalSubnet.IsLocalNetwork(address);

    /// <inheritdoc/>
    public void Dispose()
    {
        NetworkChange.NetworkAddressChanged -= OnAddressChanged;
        _debounce.Dispose();
    }
}
