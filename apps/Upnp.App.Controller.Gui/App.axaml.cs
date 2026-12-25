using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Upnp.App.Controller.Gui;

public sealed class App(Func<CancellationToken, Task<Devices>> find) : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        ThemeWindows.Register(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow { DataContext = new ControllerViewModel(find) };
        base.OnFrameworkInitializationCompleted();
    }
}
