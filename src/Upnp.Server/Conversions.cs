using System.Diagnostics;

namespace Upnp.Server;

/// <summary>The conversions that run: a few at most, one for each viewer.</summary>
internal sealed class Conversions(int most = 2)
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Running> _running = new(StringComparer.Ordinal);

    private readonly CancellationTokenSource _ending = new();

    /// <summary>Cancelled when the server stops.</summary>
    public CancellationToken Ending => _ending.Token;

    /// <summary>Ends everything that runs; nothing starts afterwards.</summary>
    public void Close()
    {
        _ending.Cancel();
        lock (_lock)
        {
            foreach (var running in _running.Values) FFmpegConverter.Kill(running.Process);
            _running.Clear();
        }
    }

    public bool Busy(string viewer)
    {
        lock (_lock) return _running.Count >= most && !_running.ContainsKey(viewer);
    }

    /// <summary>Starts a conversion and returns its output, or null when too many run. A viewer's earlier one
    /// ends: seeking asks for the new stream before the old one is gone. The fallback is started in its place if it
    /// ends by itself without a single byte, and fellBack is called once that one has given something.</summary>
    public Stream? Start(string viewer, Func<Process> start, Func<Process>? fallback = null, Action? fellBack = null)
    {
        lock (_lock)
        {
            if (_running.Remove(viewer, out var earlier)) FFmpegConverter.Kill(earlier.Process);
            if (_running.Count >= most || _ending.IsCancellationRequested) return null;
            var running = new Running(this, viewer, start(), fallback, fellBack);
            _running.Add(viewer, running);
            return running;
        }
    }

    private void End(string viewer, Running running)
    {
        lock (_lock)
        {
            // Its place may have gone to a newer one already.
            if (_running.TryGetValue(viewer, out var current) && current == running) _running.Remove(viewer);
        }
    }

    // Not one that was replaced or ended: it gives nothing either, and must stay ended.
    private bool Restart(string viewer, Running running)
    {
        lock (_lock)
        {
            if (running.Fallback is not { } fallback || _ending.IsCancellationRequested
                || !_running.TryGetValue(viewer, out var current) || current != running) return false;
            running.Fallback = null;
            var failed = running.Process;
            running.Process = fallback();
            FFmpegConverter.Kill(failed);
            failed.Dispose();
            return true;
        }
    }

    private sealed class Running(Conversions owner, string viewer, Process process, Func<Process>? fallback,
        Action? fellBack) : Stream
    {
        private int _ended;
        private bool _given, _restarted;

        public Process Process { get; set; } = process;

        public Func<Process>? Fallback { get; set; } = fallback;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            var read = await Process.StandardOutput.BaseStream.ReadAsync(buffer, cancellationToken)
                .ConfigureAwait(false);
            if (read == 0 && !_given && buffer.Length > 0 && owner.Restart(viewer, this))
            {
                _restarted = true;
                read = await Process.StandardOutput.BaseStream.ReadAsync(buffer, cancellationToken)
                    .ConfigureAwait(false);
            }
            if (read > 0 && !_given)
            {
                _given = true;
                if (_restarted) fellBack?.Invoke();
            }
            return read;
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _ended, 1) == 0)
            {
                // Out of the list first: nothing is started in its place from here on.
                owner.End(viewer, this);
                FFmpegConverter.Kill(Process);
                Process.Dispose();
            }
            base.Dispose(disposing);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
