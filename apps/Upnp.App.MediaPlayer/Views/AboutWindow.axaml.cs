using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;

namespace Upnp.App.MediaPlayer.Views;

public sealed partial class AboutWindow : Window
{
    public AboutWindow()
    {
        AvaloniaXamlLoader.Load(this);
        using var picture = typeof(AboutWindow).Assembly.GetManifestResourceStream("icon/120.png")!;
        this.FindControl<Image>("Picture")!.Source = new Bitmap(picture);
        this.FindControl<TextBlock>("Version")!.Text = L.F("Version {0}", Banner.Version);
        this.FindControl<TextBlock>("Copyright")!.Text = Banner.Copyright;
        this.FindControl<Button>("Website")!.Content = Banner.Website;
    }

    private async void OnWebsite(object? sender, RoutedEventArgs e) =>
        await Launcher.LaunchUriAsync(new Uri(Banner.Website));

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
