using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Upnp.App.MediaPlayer.Services;

namespace Upnp.App.MediaPlayer.Views;

public sealed partial class SettingsWindow : Window
{
    public SettingsWindow() => AvaloniaXamlLoader.Load(this);

    public SettingsWindow(string name) : this() => this.FindControl<TextBox>("DeviceName")!.Text = name;

    private void OnSave(object? sender, RoutedEventArgs e)
    {
        if (Settings.SaveName(this.FindControl<TextBox>("DeviceName")!.Text) is { } error)
            this.FindControl<TextBlock>("Error")!.Text = error;
        else Close();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
