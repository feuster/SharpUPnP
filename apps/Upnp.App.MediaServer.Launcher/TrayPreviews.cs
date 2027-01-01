using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Upnp.App.MediaServer.Launcher;

/// <summary>The saved preview pictures of the installed service, as the tray icon shows, makes and removes
/// them.</summary>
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
    public static async Task<(Uri Address, long Bytes, int Count, bool CanMake, bool Running)?> AskAsync(string? page)
    {
        if (page is null) return null;
        try
        {
            // The page is where "/" leads; "api/..." is below it.
            using var redirected = await Http.GetAsync(page, HttpCompletionOption.ResponseHeadersRead);
            var address = new Uri(redirected.RequestMessage!.RequestUri!, "api/previews");
            using var told = JsonDocument.Parse(await Http.GetStringAsync(address));
            // An older server says nothing of "running" and cannot make them.
            var running = told.RootElement.TryGetProperty("running", out var run) && run.GetBoolean();
            var canMake = !running && told.RootElement.TryGetProperty("running", out _)
                && told.RootElement.GetProperty("save").GetBoolean();
            return (address, told.RootElement.GetProperty("bytes").GetInt64(),
                told.RootElement.GetProperty("count").GetInt32(), canMake, running);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException
            or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    public static string Size(long bytes) => bytes < 1L << 20 ? $"{Math.Ceiling(bytes / 1024.0):N0} KB"
        : bytes < 1L << 30 ? $"{bytes / 1048576.0:N0} MB" : $"{bytes / 1073741824.0:N1} GB";

    /// <summary>Has the running server make the missing previews; false when it does not.</summary>
    public static async Task<bool> MakeAsync(Uri address)
    {
        try
        {
            using var reply = await Http.PostAsync(address, null);
            return reply.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    /// <summary>Has the running server stop making them; false when it does not.</summary>
    public static async Task<bool> HaltAsync(Uri address)
    {
        try
        {
            using var reply = await Http.DeleteAsync(new Uri(address + "/run"));
            return reply.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    /// <summary>Less than 5 % are free.</summary>
    public static bool IsLow(long free, long total) => free < total / 20;

    /// <summary>What is free on the drive of a folder, if that is little; null otherwise, and where it cannot be
    /// told, as for a network share.</summary>
    public static long? LowSpace(string? folder)
    {
        if (folder is null) return null;
        try
        {
            var drive = new DriveInfo(folder);
            return IsLow(drive.AvailableFreeSpace, drive.TotalSize) ? drive.AvailableFreeSpace : null;
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Warns that the drive is nearly full before previews are made.</summary>
    public static Window Warn(long free, Action make, WindowIcon? icon) => Question(
        L.F("Less than 5 % of the drive is free ({0}). Create the missing previews anyway?", Size(free)),
        L.T("Create anyway"), icon, (window, _, _) =>
        {
            window.Close();
            make();
        });

    /// <summary>Asks before the server deletes.</summary>
    public static Window Confirm(Uri address, long bytes, int count, WindowIcon? icon)
    {
        var size = string.Create(CultureInfo.CurrentCulture, $"{Size(bytes)} ({count:N0})");
        return Question(L.F("Delete all preview pictures ({0})? They are made again when needed.", size),
            L.T("Delete all previews"), icon, async (_, delete, text) =>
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
            });
    }

    // "Cancel" is the answer of Enter and Escape.
    private static Window Question(string question, string yes, WindowIcon? icon,
        Action<Window, Button, TextBlock> accept)
    {
        var text = new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap };
        var confirm = new Button { Content = yes };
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
                        Children = { confirm, cancel },
                    },
                },
            },
        };
        cancel.Click += (_, _) => window.Close();
        confirm.Click += (_, _) => accept(window, confirm, text);
        window.Opened += (_, _) => cancel.Focus();
        return window;
    }
}
