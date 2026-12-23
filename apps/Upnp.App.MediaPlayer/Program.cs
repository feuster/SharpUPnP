using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Upnp.App.MediaPlayer;
using Upnp.App.MediaPlayer.Services;
using Upnp.Client;
using Upnp.Controller;
using Upnp.Core;
using Upnp.Ssdp;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var log = new LogBuffer();
        var builder = Host.CreateApplicationBuilder(args);
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(log);
        builder.Logging.AddFilter("Upnp", LogLevel.Debug);
        // A player that cannot announce itself stays open and says so.
        builder.Services.Configure<HostOptions>(o =>
            o.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.Ignore);
        var name = Settings.LoadName();
        builder.Services.AddUpnpMediaRenderer<LibVlcPlaybackBackend>(o =>
        {
            if (name is not null) o.FriendlyName = name;
        });
        builder.Services.AddUpnpController();
        var host = builder.Build();
        UpnpDiagnostics.ErrorOccurred += (_, e) => log.Add("Error", e.Exception.Message);

        try
        {
            // Avalonia objects may only be made once the platform is set up.
            Func<App> app;
            try
            {
                var backend = host.Services.GetRequiredService<LibVlcPlaybackBackend>();
                var control = host.Services.GetRequiredService<IMediaRendererControl>();
                control.StateChanged += (_, s) => log.Add("Renderer", $"{s.Transport} {s.Uri?.AbsoluteUri}");
                var renderer = host.Services.GetRequiredService<IUpnpMediaRenderer>();
                var servers = Servers.Finder(host.Services.GetRequiredService<ControlPoint>(),
                    host.Services.GetRequiredService<ISsdpDiscovery>());
                app = () => new App(control, renderer, backend, log, servers);
                // Ctrl+C and SIGTERM reach the host only: the window has to be told.
                host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.Register(() =>
                    Dispatcher.UIThread.Post(() => (Application.Current?.ApplicationLifetime
                        as IClassicDesktopStyleApplicationLifetime)?.MainWindow?.Close()));
                host.Start();
            }
            catch (LibVlcMissingException e)
            {
                Console.Error.WriteLine(e.Message);
                var message = e.Message;
                app = () => new App(message);
            }
            var code = AppBuilder.Configure(app).UsePlatformDetect().StartWithClassicDesktopLifetime(args);
            // Says goodbye on the network.
            host.StopAsync().GetAwaiter().GetResult();
            return code;
        }
        finally
        {
            ((IAsyncDisposable)host).DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}
