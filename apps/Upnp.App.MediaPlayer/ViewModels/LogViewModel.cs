using System.Collections.ObjectModel;
using Upnp.App.MediaPlayer.Services;

namespace Upnp.App.MediaPlayer.ViewModels;

/// <summary>The log drawer.</summary>
public sealed class LogViewModel : IDisposable
{
    private readonly LogBuffer _buffer;
    private readonly Action<Action> _post;

    public LogViewModel(LogBuffer buffer, Action<Action> post)
    {
        _buffer = buffer;
        _post = post;
        buffer.Added += OnAdded;
        foreach (var line in buffer.Lines) Add(line);
    }

    public ObservableCollection<string> Lines { get; } = [];

    public void Dispose() => _buffer.Added -= OnAdded;

    private void OnAdded(object? sender, string line) => _post(() => Add(line));

    private void Add(string line)
    {
        Lines.Add(line);
        while (Lines.Count > _buffer.Capacity) Lines.RemoveAt(0);
    }
}
