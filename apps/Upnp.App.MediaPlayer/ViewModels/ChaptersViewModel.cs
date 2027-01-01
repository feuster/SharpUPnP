using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Upnp.Core;

namespace Upnp.App.MediaPlayer.ViewModels;

/// <summary>One place of the chapter bar.</summary>
public sealed class ChapterItem(double start, string label, ICommand jump) : ObservableObject
{
    private object? _picture;
    private bool _isCurrent;

    public double Start { get; } = start;
    public string Label { get; } = label;
    public ICommand Jump { get; } = jump;

    /// <summary>Null until it is there.</summary>
    public object? Picture { get => _picture; set => SetProperty(ref _picture, value); }

    public bool IsCurrent { get => _isCurrent; set => SetProperty(ref _isCurrent, value); }
}

/// <summary>
/// The chapter bar of the full screen. Its pictures are asked for one after the other from when the film plays,
/// those around the current place first, and are forgotten with the film.
/// </summary>
public sealed class ChaptersViewModel : ObservableObject
{
    private readonly IChapters? _chapters;
    private readonly TransportViewModel _transport;
    private readonly Func<Frame, object> _draw;
    private readonly Func<bool> _enabled;
    private CancellationTokenSource _film = new();
    private IReadOnlyList<ChapterItem> _items = [];
    private bool _isSmall, _isOpen;
    private int _current = -1;

    /// <param name="draw">Makes of a picture what the view shows.</param>
    public ChaptersViewModel(IChapters? chapters, TransportViewModel transport, Action<Action> post,
        Func<Frame, object> draw, Func<bool> enabled)
    {
        (_chapters, _transport, _draw, _enabled) = (chapters, transport, draw, enabled);
        ToggleCommand = new RelayCommand(() => IsOpen = !IsOpen);
        transport.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TransportViewModel.Position)) Mark();
        };
        if (chapters is not null) chapters.MarksChanged += (_, _) => post(Fill);
    }

    public IReadOnlyList<ChapterItem> Items
    {
        get => _items;
        private set
        {
            if (!SetProperty(ref _items, value)) return;
            OnPropertyChanged(nameof(HasItems));
            OnPropertyChanged(nameof(ShowsToggle));
            OnPropertyChanged(nameof(ShowsBar));
        }
    }

    public bool HasItems => Items.Count > 0;

    /// <summary>The screen has no room to show the bar by itself: a button brings it.</summary>
    public bool IsSmall
    {
        get => _isSmall;
        set
        {
            if (!SetProperty(ref _isSmall, value)) return;
            OnPropertyChanged(nameof(ShowsToggle));
            OnPropertyChanged(nameof(ShowsBar));
        }
    }

    public bool IsOpen
    {
        get => _isOpen;
        set
        {
            if (SetProperty(ref _isOpen, value)) OnPropertyChanged(nameof(ShowsBar));
        }
    }

    public bool ShowsToggle => IsSmall && HasItems;
    public bool ShowsBar => HasItems && (!IsSmall || IsOpen);
    public ICommand ToggleCommand { get; }

    /// <summary>The loading of the pictures, for the tests to await.</summary>
    public Task Loading { get; private set; } = Task.CompletedTask;

    /// <summary>Takes a changed setting up while the film plays.</summary>
    public void Refresh()
    {
        if (_chapters is not null && _enabled() != HasItems) Fill();
    }

    private void Fill()
    {
        _film.Cancel();
        _film = new();
        _current = -1;
        var marks = _enabled() ? _chapters!.Marks : [];
        Items = [.. marks.Select(mark => new ChapterItem(mark.Start, Label(mark),
            new AsyncRelayCommand(() => JumpAsync(mark.Start))))];
        Mark();
        if (HasItems) Loading = LoadAsync(Items, _film.Token);
    }

    private static string Label(ChapterMark mark)
    {
        var time = TimeSpan.FromSeconds(Math.Floor(mark.Start));
        var at = time.ToString(time.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss");
        return mark.Title.Length == 0 ? at : at + " " + mark.Title;
    }

    // Through the control like the slider, so controllers hear of it.
    private async Task JumpAsync(double second)
    {
        _transport.BeginSeek();
        _transport.Position = second;
        await _transport.EndSeekAsync();
    }

    private void Mark()
    {
        if (!HasItems) return;
        var now = 0;
        for (var i = 1; i < Items.Count && Items[i].Start <= _transport.Position + .5; i++) now = i;
        if (now == _current) return;
        if (_current >= 0) Items[_current].IsCurrent = false;
        _current = now;
        Items[now].IsCurrent = true;
    }

    // On the window's thread between the pictures; the making of each one is not.
    private async Task LoadAsync(IReadOnlyList<ChapterItem> items, CancellationToken film)
    {
        var left = Enumerable.Range(0, items.Count).ToList();
        var missed = 0;
        try
        {
            while (left.Count > 0)
            {
                var next = left.MinBy(i => Math.Abs(i - _current));
                left.Remove(next);
                // A little into it: a chapter often begins in black.
                var frame = await _chapters!.PictureAsync(items[next].Start + 2, film);
                if (film.IsCancellationRequested) return;
                if (frame is not null) items[next].Picture = _draw(frame);
                // Twice in a row: this film gives none, and each try costs a wait beside it.
                if (frame is not null) missed = 0;
                else if (++missed == 2) return;
            }
        }
        catch (OperationCanceledException)
        {
            // Another film.
        }
        catch (Exception e)
        {
            // A bar without pictures still jumps.
            UpnpDiagnostics.Report(e);
        }
    }
}
