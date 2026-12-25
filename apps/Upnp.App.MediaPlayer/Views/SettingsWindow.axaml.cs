using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Upnp.App.MediaPlayer.Services;

namespace Upnp.App.MediaPlayer.Views;

public sealed partial class SettingsWindow : Window
{
    private readonly ComboBox _theme = ThemeWindows.Picker();

    public SettingsWindow()
    {
        AvaloniaXamlLoader.Load(this);
        this.FindControl<Panel>("ThemeChoice")!.Children.Add(_theme);
    }

    public SettingsWindow(string name) : this() => this.FindControl<TextBox>("DeviceName")!.Text = name;

    private void OnSave(object? sender, RoutedEventArgs e)
    {
        if ((Settings.SaveName(this.FindControl<TextBox>("DeviceName")!.Text) ?? ThemeWindows.Keep(_theme)) is { } error)
            this.FindControl<TextBlock>("Error")!.Text = error;
        else Close();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
