using Avalonia;
using Microsoft.Extensions.DependencyInjection;
using Upnp.App.Controller.Gui;
using Upnp.Controller;
using Upnp.Ssdp;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        L.Use(L.Saved());
        using var services = new ServiceCollection().AddUpnpController().BuildServiceProvider();
        var network = new Network(services.GetRequiredService<ControlPoint>(),
            services.GetRequiredService<ISsdpDiscovery>());
        return AppBuilder.Configure(() => new App(network.FindAsync)).UsePlatformDetect()
            .StartWithClassicDesktopLifetime(args);
    }
}
