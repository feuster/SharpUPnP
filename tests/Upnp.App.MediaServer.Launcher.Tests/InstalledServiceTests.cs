using System.Net;
using Xunit;

namespace Upnp.App.MediaServer.Launcher.Tests;

public sealed class InstalledServiceTests
{
    private const string Program = @"C:\Program Files\SharpUPnP\media-server\Upnp.App.MediaServer.exe";
    private static readonly IPAddress Lan = IPAddress.Parse("192.168.0.2");

    private static InstalledService Service(string arguments, string? file = null) =>
        InstalledService.Parse($"\"{Program}\" {arguments}", file);

    [Fact]
    public void The_program_is_the_first_word() => Assert.Equal(Program, Service("").Program);

    [Fact]
    public void A_web_port_is_opened_on_this_computer_and_copied_for_others()
    {
        var service = Service(@"--MediaServer:Folders:0=D:\ --MediaServer:WebPort=80");

        Assert.Equal("http://localhost/", service.Page(Lan));
        Assert.Equal("http://192.168.0.2/", service.Address(Lan));
    }

    [Fact]
    public void Without_a_web_port_both_name_the_address_in_the_network()
    {
        var service = Service("");

        Assert.Equal("http://192.168.0.2:8290/", service.Page(Lan));
        Assert.Equal("http://192.168.0.2:8290/", service.Address(Lan));
    }

    [Fact]
    public void The_command_line_counts_before_the_file()
    {
        const string file = """{ "MediaServer": { "Port": 9000, "WebPort": "8080" } } // as the server reads it""";

        Assert.Equal("http://localhost:8080/", Service("", file).Page(Lan));
        Assert.Equal("http://192.168.0.2:9000/", Service("--MediaServer:WebPort=0", file).Page(Lan));
    }

    [Fact]
    public void There_is_no_address_without_a_web_page()
    {
        var service = Service("--MediaServer:WebPage=false");

        Assert.Null(service.Page(Lan));
        Assert.Null(service.Address(Lan));
    }

    [Fact]
    public void All_settings_of_the_service_fill_the_window()
    {
        const string file = """
            { "MediaServer": { "Folders": [ "E:\\Old", "E:\\Second" ], "FriendlyName": "Home", "Port": 9000 } }
            """;

        var settings = Service(@"""--MediaServer:Folders:0=C:\My Music"" --MediaServer:FFmpegPath=C:\Bin\ffmpeg.exe "
            + "--MediaServer:Conversion=Balanced --MediaServer:WebPort=80 --MediaServer:WebUpload=true --MediaServer:Ftp=True "
            + "--MediaServer:FtpPlain=false --MediaServer:FtpPort=2200 --MediaServer:User=me "
            + "--MediaServer:PasswordHash=pbkdf2-sha256.600000.a+b=.c/d=", file).Window();

        Assert.Equal(Program, settings.Program);
        // The command line replaces the file's first folder; the second stays.
        Assert.Equal([@"C:\My Music", @"E:\Second"], settings.Folders);
        Assert.Equal("Home", settings.FriendlyName);
        Assert.Equal("9000", settings.Port);
        Assert.Equal("80", settings.WebPort);
        Assert.True(settings.WebPage);
        Assert.Equal(@"C:\Bin\ffmpeg.exe", settings.FFmpegPath);
        Assert.Equal("", settings.RescanInterval);
        Assert.Equal("balanced", settings.Conversion);
        Assert.Equal("light", Service("", file).Window().Conversion);
        Assert.True(settings.WebUpload);
        Assert.True(settings.Ftp);
        Assert.False(settings.FtpPlain);
        Assert.Equal("2200", settings.FtpPort);
        Assert.Equal("me", settings.User);
        Assert.Equal("pbkdf2-sha256.600000.a+b=.c/d=", settings.PasswordHash);
    }

    [Theory]
    // As the server writes the command line of a Windows service.
    [InlineData(@"""C:\a b\s.exe"" ""--x=D:\dir with\\""", @"C:\a b\s.exe|--x=D:\dir with\")]
    [InlineData(@"s.exe ""--n=say \""hi\"""" --p=D:\", @"s.exe|--n=say ""hi""|--p=D:\")]
    public void A_command_line_is_taken_apart_as_Windows_does(string line, string words) =>
        Assert.Equal(words.Split('|'), InstalledService.Words(line, unit: false));

    [Fact]
    public void A_systemd_command_line_is_taken_apart() => Assert.Equal(["/opt/a b/s", "--n=50% $5 \\"],
        InstalledService.Words("""
            "/opt/a b/s" "--n=50%% $$5 \\"
            """, unit: true));
}
