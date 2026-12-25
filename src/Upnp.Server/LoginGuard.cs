using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Upnp.Core;

namespace Upnp.Server;

internal enum LoginResult { Ok, Wrong, Blocked }

/// <summary>Checks the one user, for the web page and FTP together, and slows down whoever guesses.</summary>
internal sealed class LoginGuard(string user, string passwordHash, ILogger logger, TimeProvider? time = null)
{
    internal const int MaxFailures = 5;
    private static readonly TimeSpan Block = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(1);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<IPAddress, (int Failures, DateTimeOffset Last)> _sources = [];
    // Each check costs a good part of a second of a core.
    private readonly SemaphoreSlim _checks = new(2, 2);

    public async Task<LoginResult> CheckAsync(IPAddress source, string name, string password, CancellationToken ct)
    {
        lock (_sources)
        {
            var now = _time.GetUtcNow();
            if (_sources.Count > 1000)
                foreach (var old in _sources.Where(s => now - s.Value.Last > Block).Select(s => s.Key).ToList())
                    _sources.Remove(old);
            var (failures, last) = _sources.GetValueOrDefault(source);
            if (now - last > Block) failures = 0;
            // Counted before the check: many at once get no more tries than one after the other.
            if (failures >= MaxFailures) return LoginResult.Blocked;
            _sources[source] = (failures + 1, now);
        }

        await _checks.WaitAsync(ct).ConfigureAwait(false);
        bool right;
        try
        {
            // The password is checked for a wrong name too: both take the same time.
            var matches = await Task.Run(() => PasswordHash.Verify(password, passwordHash), ct).ConfigureAwait(false);
            right = matches & CryptographicOperations.FixedTimeEquals(
                SHA256.HashData(Encoding.UTF8.GetBytes(name)), SHA256.HashData(Encoding.UTF8.GetBytes(user)));
        }
        finally
        {
            _checks.Release();
        }

        if (right)
        {
            lock (_sources) _sources.Remove(source);
            return LoginResult.Ok;
        }
        logger.LogWarning("A login from {Address} failed", source);
        await Task.Delay(Delay, _time, ct).ConfigureAwait(false);
        return LoginResult.Wrong;
    }
}
