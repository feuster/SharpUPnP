using Upnp.Core;

namespace Upnp.Client;

/// <summary>Collects changed state variables into LastChange documents, at most one per interval.</summary>
internal sealed class LastChangeQueue : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(200);
    private readonly LastChangeKind _kind;
    private readonly Func<IReadOnlyList<LastChangeVariable>> _read;
    private readonly Action<string> _send;
    private readonly Lock _lock = new();
    private readonly Timer _timer;
    private readonly HashSet<string> _dirty = [];
    private Dictionary<string, string> _sent;
    private long _last = long.MinValue / 2;
    private bool _pending;

    public LastChangeQueue(LastChangeKind kind, Func<IReadOnlyList<LastChangeVariable>> read, Action<string> send)
    {
        (_kind, _read, _send) = (kind, read, send);
        _sent = read().ToDictionary(v => v.Name, v => v.Value);
        _timer = new(_ => Flush());
    }

    /// <summary>Everything, for a new subscriber.</summary>
    public string Full() => LastChangeSerializer.Write(new(_kind, _read()));

    /// <summary>Something may have changed.</summary>
    public void Poke()
    {
        lock (_lock)
        {
            // A value that changes and changes back within an interval is still sent: a new subscriber may have
            // seen the value in between.
            foreach (var variable in _read())
                if (_sent.GetValueOrDefault(variable.Name) != variable.Value)
                    _dirty.Add(variable.Name);
            if (_pending || _dirty.Count == 0) return;
            _pending = true;
            var wait = Interval.TotalMilliseconds - (Environment.TickCount64 - _last);
            _timer.Change((long)Math.Max(0, wait), Timeout.Infinite);
        }
    }

    public void Dispose() => _timer.Dispose();

    private void Flush()
    {
        lock (_lock)
        {
            _pending = false;
            var now = _read();
            var changed = now.Where(v => _dirty.Contains(v.Name)).ToList();
            _dirty.Clear();
            _sent = now.ToDictionary(v => v.Name, v => v.Value);
            if (changed.Count == 0) return;
            _last = Environment.TickCount64;
            try
            {
                _send(LastChangeSerializer.Write(new(_kind, changed)));
            }
            catch (Exception e)
            {
                // On a timer thread an exception would end the process.
                UpnpDiagnostics.Report(e);
            }
        }
    }
}
