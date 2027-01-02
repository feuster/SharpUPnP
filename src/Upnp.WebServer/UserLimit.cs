using System.Net;

namespace Upnp.WebServer;

/// <summary>
/// How many devices are served at once. A device, told by its address, holds its place while a request of it runs and
/// for two minutes after: a player takes a file in many requests, and a page asks now and then.
/// </summary>
/// <remarks>Shared by all servers of a device, so that it counts once on whatever address it asks.</remarks>
public sealed class UserLimit(int max, TimeProvider? time = null)
{
    private static readonly TimeSpan Held = TimeSpan.FromMinutes(2);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<IPAddress, (int Running, long Last)> _users = [];

    /// <summary>A place for one request, given back by disposal; null when all places are others'.</summary>
    public IDisposable? Enter(IPAddress user)
    {
        lock (_users)
        {
            foreach (var gone in _users.Where(u => u.Value.Running == 0 && _time.GetElapsedTime(u.Value.Last) >= Held)
                .Select(u => u.Key).ToList())
                _users.Remove(gone);
            if (!_users.TryGetValue(user, out var known) && _users.Count >= max) return null;
            _users[user] = (known.Running + 1, _time.GetTimestamp());
        }
        return new Place(this, user);
    }

    private void Leave(IPAddress user)
    {
        lock (_users) _users[user] = (_users[user].Running - 1, _time.GetTimestamp());
    }

    private sealed class Place(UserLimit limit, IPAddress user) : IDisposable
    {
        private int _left;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _left, 1) == 0) limit.Leave(user);
        }
    }
}
