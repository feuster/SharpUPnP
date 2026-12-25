using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;

namespace Upnp.App.MediaServer.Launcher;

internal static class Program
{
    public const string TrayOption = "--tray";

    [STAThread]
    private static int Main(string[] args)
    {
        // One icon per user session; the setup and a second start by hand must not add another.
        Mutex? only = null;
        if (args.Contains(TrayOption))
        {
            only = new Mutex(false, @"Local\SharpUPnP.MediaServer.Tray", out var first);
            if (!first) return 0;
        }
        using var held = only;
        return AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }
}

internal sealed class App : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (desktop.Args?.Contains(Program.TrayOption) == true) Tray.Show(this, desktop);
            else desktop.MainWindow = new MainWindow();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
