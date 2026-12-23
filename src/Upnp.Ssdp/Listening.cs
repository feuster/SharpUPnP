using System.Runtime.CompilerServices;

namespace Upnp.Ssdp;

internal static class Listening
{
    /// <summary>Datagrams on port 1900. The sockets are reopened when the addresses change.</summary>
    public static async IAsyncEnumerable<SsdpPacket> ReceiveAsync(INetworkInterfaceProvider interfaces,
        ISsdpChannelFactory channels, [EnumeratorCancellation] CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            using var changed = CancellationTokenSource.CreateLinkedTokenSource(ct);
            void OnChanged(object? sender, EventArgs e)
            {
                // The event may still be running its handlers when this one is already gone.
                try
                {
                    changed.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }
            interfaces.Changed += OnChanged;
            try
            {
                using var channel = channels.Open(interfaces.GetEligibleInterfaces(), listen: true);
                await using var packets = channel.ReceiveAsync(changed.Token).GetAsyncEnumerator(changed.Token);
                while (true)
                {
                    try
                    {
                        // Nothing more to come and no change: stop, instead of reopening in a loop.
                        if (!await packets.MoveNextAsync().ConfigureAwait(false)) yield break;
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        break;
                    }
                    yield return packets.Current;
                }
            }
            finally
            {
                interfaces.Changed -= OnChanged;
            }
        }
    }
}
