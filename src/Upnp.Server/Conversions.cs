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
    /// ends: seeking asks for the new stream before the old one is gone.</summary>
    public Stream? Start(string viewer, Func<Process> start)
    {
        lock (_lock)
        {
            if (_running.Remove(viewer, out var earlier)) FFmpegConverter.Kill(earlier.Process);
            if (_running.Count >= most || _ending.IsCancellationRequested) return null;
            var running = new Running(this, viewer, start());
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

    private sealed class Running(Conversions owner, string viewer, Process process) : Stream
    {
        private int _ended;

        public Process Process => process;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            process.StandardOutput.BaseStream.ReadAsync(buffer, cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) =>
            process.StandardOutput.BaseStream.Read(buffer, offset, count);

        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _ended, 1) == 0)
            {
                FFmpegConverter.Kill(process);
                owner.End(viewer, this);
                process.Dispose();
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
