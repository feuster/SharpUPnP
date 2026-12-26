using System.Runtime.InteropServices;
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
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);

    [DllImport("kernel32.dll")]
    private static extern bool FreeConsole();

    [STAThread]
    private static int Main(string[] args)
    {
        // A window program has no terminal of its own on Windows: it writes into the one it was started from.
        if (OperatingSystem.IsWindows()) AttachConsole(-1);
        var banner = Banner.Line("Media Player");
        Console.WriteLine(banner);
        // Let go again: Ctrl+C typed at the prompt, or closing the terminal, must not end the player.
        if (OperatingSystem.IsWindows()) FreeConsole();
        // What is not an option is a file or folder to play, as "Open with" passes it.
        var open = args.Where(a => !a.StartsWith('-')).ToList();
        // Before any text of a window is made.
        L.Use(L.Saved());
        var log = new LogBuffer();
        log.Add("Player", banner);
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
            o.Icons = AppIcons.Of(typeof(Program).Assembly);
        });
        builder.Services.AddUpnpController();
        var host = builder.Build();
        UpnpDiagnostics.ErrorOccurred += (_, e) => log.Report(e.Exception);
        var code = 0;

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
                app = () => new App(control, renderer, backend, log, servers, () => host.StopAsync(), open);
                // Ctrl+C and SIGTERM reach the host only: the window has to be told.
                host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.Register(() =>
                    Dispatcher.UIThread.Post(() => (Application.Current?.ApplicationLifetime
                        as IClassicDesktopStyleApplicationLifetime)?.MainWindow?.Close()));
                host.Start();
            }
            catch (LibVlcMissingException e)
            {
                Console.Error.WriteLine(e.Message);
                var message = L.T(e.Message);
                app = () => new App(message);
            }
            code = AppBuilder.Configure(app).UsePlatformDetect().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            // LibVLC can hang while it stops: the process must end all the same.
            var shutdown = Task.Run(async () =>
            {
                // Says goodbye on the network, unless the window has done so.
                await host.StopAsync();
                await ((IAsyncDisposable)host).DisposeAsync();
            });
            if (!shutdown.Wait(TimeSpan.FromSeconds(10))) Environment.Exit(code);
        }
        return code;
    }
}
