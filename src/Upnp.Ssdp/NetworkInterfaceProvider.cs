using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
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

/// <summary>The interfaces of this machine.</summary>
public sealed class NetworkInterfaceProvider : INetworkInterfaceProvider, IDisposable
{
    private readonly Timer _debounce;

    /// <summary>Starts watching for address changes.</summary>
    public NetworkInterfaceProvider()
    {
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
                    result.Add(new(address, unicast.PrefixLength, index, adapter.Name));
                }
            }
        }
        catch (NetworkInformationException e)
        {
            UpnpDiagnostics.Report(e);
        }
        return result;
    }

    internal static bool IsEligible(OperationalStatus status, NetworkInterfaceType type, bool multicast,
        IPAddress address) =>
        status == OperationalStatus.Up && type != NetworkInterfaceType.Loopback && multicast
        && !IPAddress.IsLoopback(address) && IsLocal(address);

    private static bool IsLocal(IPAddress address)
    {
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal;
        var b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && (b[1] & 0xF0) == 16) || (b[0] == 192 && b[1] == 168)
               || (b[0] == 169 && b[1] == 254);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        NetworkChange.NetworkAddressChanged -= OnAddressChanged;
        _debounce.Dispose();
    }
}
