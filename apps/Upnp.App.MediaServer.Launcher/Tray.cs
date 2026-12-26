using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Upnp.App.MediaServer.Launcher;

/// <summary>"--tray": an icon beside the clock for the installed service, which cannot show one itself.</summary>
internal static class Tray
{
    private const string Title = "SharpUPnP Media Server";

    public static void Show(Application app, IClassicDesktopStyleApplicationLifetime desktop)
    {
        // Closing the settings must not take the icon along.
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        MainWindow? window = null;
        // The clipboard belongs to a window; this one is never shown.
        var hidden = new Window();
        var icon = new TrayIcon
        {
            Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://Upnp.App.MediaServer.Launcher/Assets/icon.ico"))),
            ToolTipText = Title,
        };

        static void Open(string? url)
        {
            if (url is null) return;
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
            }
            catch (Win32Exception e)
            {
                Trace.TraceWarning(e.Message);
            }
        }

        void Settings()
        {
            if (window is null)
            {
                window = new();
                window.Closed += (_, _) => window = null;
            }
            window.Show();
            window.Activate();
        }

        async void Service(string verb)
        {
            if (InstalledService.Find() is not { } service) return;
            try
            {
                var code = await InstalledService.RunElevatedAsync(service.Program, ["service", verb]);
                icon.ToolTipText = code == 0 ? Title : $"{Title}: {L.F("service {0} failed (code {1})", verb, code)}";
            }
            // The rights were refused: nothing changes.
            catch (Win32Exception e)
            {
                Trace.TraceWarning(e.Message);
            }
        }

        static NativeMenuItem Item(string header, Action click)
        {
            var item = new NativeMenuItem(header);
            item.Click += (_, _) => click();
            return item;
        }

        var page = Item(L.T("Open web page"),
            () => Open(InstalledService.Find()?.Page(InstalledService.LanAddress())));
        var copy = Item(L.T("Copy address"), async () =>
        {
            if (InstalledService.Find()?.Address(InstalledService.LanAddress()) is { } address
                && hidden.Clipboard is { } clipboard)
                await clipboard.SetTextAsync(address);
        });
        var start = Item(L.T("Start service"), () => Service("start"));
        var stop = Item(L.T("Stop service"), () => Service("stop"));
        icon.Menu = new NativeMenu
        {
            page, copy, new NativeMenuItemSeparator(), Item(L.T("Settings..."), Settings), start, stop,
            new NativeMenuItemSeparator(), Item(L.T("Exit"), () => desktop.Shutdown()),
        };
        icon.Clicked += (_, _) => Settings();

        void Refresh()
        {
            var service = InstalledService.Find();
            var address = service?.Address(InstalledService.LanAddress());
            page.IsEnabled = service?.Page(InstalledService.LanAddress()) is not null;
            copy.IsEnabled = address is not null;
            // shortcut: elsewhere than on Windows a service is started with sudo in a terminal.
            start.IsEnabled = stop.IsEnabled = service is not null && OperatingSystem.IsWindows();
        }

        Refresh();
        // The service and the network may change at any time; the menu does not say when it opens.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        timer.Tick += (_, _) => Refresh();
        timer.Start();
        TrayIcon.SetIcons(app, [icon]);
    }
}
