using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Upnp.App.MediaPlayer.ViewModels;

namespace Upnp.App.MediaPlayer.Services;

/// <summary>Keeps the last log lines in memory.</summary>
public sealed class LogBuffer(int capacity = 500) : ILoggerProvider
{
    private const int MaxLine = 500;
    private readonly Queue<string> _lines = new();

    public int Capacity { get; } = capacity;

    public event EventHandler<string>? Added;

    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_lines) return [.. _lines];
        }
    }

    public void Add(string source, string message)
    {
        // Messages carry what other devices sent.
        var line = $"{DateTime.Now:HH:mm:ss} {source}: {Text.Clean(message.ReplaceLineEndings(" "))}";
        if (line.Length > MaxLine) line = line[..MaxLine];
        lock (_lines)
        {
            _lines.Enqueue(line);
            while (_lines.Count > Capacity) _lines.Dequeue();
        }
        Added?.Invoke(this, line);
    }

    // Those that are logged already: several layers report the same one.
    private readonly ConditionalWeakTable<Exception, object> _reported = new();

    /// <summary>Logs an error once, with what caused it.</summary>
    public void Report(Exception error)
    {
        if (_reported.TryAdd(error, this)) Add("Error", Describe(error));
    }

    private static string Describe(Exception error)
    {
        var text = error.Message;
        for (var cause = error.InnerException; cause is not null; cause = cause.InnerException)
            text += " ← " + cause.Message;
        return text;
    }

    public ILogger CreateLogger(string categoryName) =>
        new Logger(this, categoryName[(categoryName.LastIndexOf('.') + 1)..]);

    public void Dispose()
    {
    }

    private sealed class Logger(LogBuffer buffer, string source) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var message = formatter(state, exception);
            // Libraries log an error and report it too.
            if (exception is not null) buffer._reported.TryAdd(exception, buffer);
            buffer.Add(source, exception is null ? message : $"{message} ({Describe(exception)})");
        }
    }
}
