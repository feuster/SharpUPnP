using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Upnp.App.MediaServer.Launcher;

/// <summary>The saved preview pictures of the installed service, as the tray icon shows and removes them.</summary>
internal static class TrayPreviews
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    // Tens of thousands of files on a slow drive take their time.
    private static readonly HttpClient Deleting = new() { Timeout = TimeSpan.FromMinutes(15) };

    /// <summary>Where the service keeps preview pictures; null while there is no such folder.</summary>
    public static string? Folder(InstalledService? service) =>
        DataFolder(service) is { } data && Path.Combine(data, "previews") is var folder && Directory.Exists(folder)
            ? folder : null;

    /// <summary>Where the service keeps the tags of the media.</summary>
    public static string? DataFolder(InstalledService? service)
    {
        if (service is null) return null;
        var folder = service.Settings.GetValueOrDefault("StateDirectory") is { Length: > 0 } set ? set
            : OperatingSystem.IsWindows()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    Upnp.Core.ProductInfo.Name)
                : "/var/lib/sharpupnp";
        return Directory.Exists(folder) ? folder : null;
    }

    /// <summary>What the running server says it has saved; null when it does not answer.</summary>
    public static async Task<(Uri Address, long Bytes, int Count)?> AskAsync(string? page)
    {
        if (page is null) return null;
        try
        {
            // The page is where "/" leads; "api/..." is below it.
            using var redirected = await Http.GetAsync(page, HttpCompletionOption.ResponseHeadersRead);
            var address = new Uri(redirected.RequestMessage!.RequestUri!, "api/previews");
            using var told = JsonDocument.Parse(await Http.GetStringAsync(address));
            return (address, told.RootElement.GetProperty("bytes").GetInt64(),
                told.RootElement.GetProperty("count").GetInt32());
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException
            or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    public static string Size(long bytes) => bytes < 1L << 20 ? $"{Math.Ceiling(bytes / 1024.0):N0} KB"
        : bytes < 1L << 30 ? $"{bytes / 1048576.0:N0} MB" : $"{bytes / 1073741824.0:N1} GB";

    /// <summary>Asks before the server deletes; "Cancel" is the answer of Enter and Escape.</summary>
    public static Window Confirm(Uri address, long bytes, int count, WindowIcon? icon)
    {
        var size = string.Create(CultureInfo.CurrentCulture, $"{Size(bytes)} ({count:N0})");
        var text = new TextBlock
        {
            Text = L.F("Delete all preview pictures ({0})? They are made again when needed.", size),
            TextWrapping = TextWrapping.Wrap,
        };
        var delete = new Button { Content = L.T("Delete all previews") };
        var cancel = new Button { Content = L.T("Cancel"), IsCancel = true, IsDefault = true };
        var window = new Window
        {
            Title = "SharpUPnP Media Server",
            Icon = icon,
            Width = 380,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new StackPanel
            {
                Margin = new Thickness(24),
                Spacing = 16,
                Children =
                {
                    text,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 12,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Children = { delete, cancel },
                    },
                },
            },
        };
        cancel.Click += (_, _) => window.Close();
        delete.Click += async (_, _) =>
        {
            delete.IsEnabled = false;
            var done = false;
            try
            {
                using var reply = await Deleting.DeleteAsync(address);
                done = reply.IsSuccessStatusCode;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { }
            text.Text = L.T(done ? "Previews deleted" : "Not all previews could be deleted");
            delete.IsVisible = false;
        };
        window.Opened += (_, _) => cancel.Focus();
        return window;
    }
}
