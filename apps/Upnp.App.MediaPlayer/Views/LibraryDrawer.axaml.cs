using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Upnp.App.MediaPlayer.ViewModels;

namespace Upnp.App.MediaPlayer.Views;

public sealed partial class LibraryDrawer : UserControl
{
    private readonly ListBox _list;
    // The list was used: the next one gets the keyboard, which is lost with the old entries.
    private bool _refocus;

    public LibraryDrawer()
    {
        AvaloniaXamlLoader.Load(this);
        var entries = _list = this.FindControl<ListBox>("Entries")!;
        entries.PropertyChanged += (_, change) =>
        {
            // A list fills after it is shown.
            if (change.Property == ItemsControl.ItemsSourceProperty || change.Property == ItemsControl.ItemCountProperty)
                Dispatcher.UIThread.Post(Refocus);
        };
        // Who presses it is at the button, not in the list.
        this.FindControl<Button>("Refresh")!.Click += (_, _) => _refocus = false;
        this.FindControl<Button>("Slideshow")!.Click += (_, _) => _ = SlideshowAsync();
        entries.DoubleTapped += (_, e) =>
        {
            // Not the scroll bar or the empty space below the list.
            if ((e.Source as Control)?.DataContext is LibraryEntry entry) Open(entry);
        };
        entries.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && entries.SelectedItem is LibraryEntry entry) Open(entry);
            else if (e.Key == Key.Back) Back();
            else return;
            e.Handled = true;
        };
    }

    private void Open(LibraryEntry entry)
    {
        _refocus = entry.IsFolder;
        (DataContext as Screen)?.Library.OpenCommand.Execute(entry);
    }

    // Plays the listed pictures from the first and starts the slideshow. What fails is shown by the two view models.
    private async Task SlideshowAsync()
    {
        if (DataContext is not Screen { Library.FirstPicture: { } first } screen) return;
        await screen.Library.OpenCommand.ExecuteAsync(first);
        await screen.Transport.StartSlideshowAsync();
    }

    private void Back()
    {
        var library = (DataContext as Screen)?.Library;
        // At the servers there is nowhere to go.
        if (library is not { CanGoBack: true }) return;
        _refocus = true;
        library.BackCommand.Execute(null);
    }

    private void Refocus()
    {
        if (!_refocus) return;
        // Empty while loading or for good: the list itself keeps the keyboard, so that Backspace leads out.
        if (_list.ItemCount == 0)
        {
            _list.Focus(NavigationMethod.Directional);
            return;
        }
        _refocus = false;
        _list.SelectedIndex = 0;
        _list.UpdateLayout();
        _list.ContainerFromIndex(0)?.Focus(NavigationMethod.Directional);
    }
}
